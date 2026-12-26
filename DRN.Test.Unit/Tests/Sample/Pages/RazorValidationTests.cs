using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Scope;
using static DRN.Framework.Testing.Providers.IdentityManagerSubstitutes;
using static DRN.Test.Unit.Tests.Sample.Identity.SampleIdentityTestSupport;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sample.Application.Services.SampleIdentity;
using Sample.Domain.SampleIdentity.Users;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using Sample.Hosted.Helpers;
using Sample.Hosted.Pages.User;
using Sample.Hosted.Pages.User.Management;
using Sample.Hosted.Pages.User.Profile;

namespace DRN.Test.Unit.Tests.Sample.Pages;

public class RazorValidationTests
{
    [Theory]
    [DataInlineUnit]
    public async Task Missing_Profile_User_Should_Keep_The_NotFound_Diagnostic_Private(DrnTestContextUnit context)
    {
        ScopeContext.InitializeForTest(context);
        ScopeContext.Problem.Detail = "Profile unavailable.";
        using var users = CreateUserManager<SampleUser>();
        var http = new DefaultHttpContext { RequestServices = context };
        users.GetUserAsync(http.User).Returns((SampleUser?)null);
        var profile = new UserProfileService(users, Substitute.For<IUserProfileRepository>());
        var pictures = Substitute.For<IProfilePictureService>();
        var page = new ProfilePictureModel(pictures, users, null!)
        {
            Input = new ProfilePictureInput { ProfilePicture = Substitute.For<IFormFile>() },
            PageContext = new PageContext { HttpContext = http }
        };

        Func<Task> edit = () => profile.GetUserProfileEditModelAsync(http.User);
        Func<Task> upload = () => page.OnPostAsync();
        await edit.Should().ThrowExactlyAsync<NotFoundException>().WithMessage("User not found");
        await upload.Should().ThrowExactlyAsync<NotFoundException>().WithMessage("User not found");
        ScopeContext.Problem.Detail.Should().Be("Profile unavailable.");
        await pictures.DidNotReceive().CreateProfilePictureAsync(Arg.Any<SampleUser>(), Arg.Any<Stream>(), Arg.Any<long>());
    }

    [Fact]
    public async Task Oversized_Picture_Should_Report_The_Bound_Field_Without_Saving()
    {
        var service = Substitute.For<IProfilePictureService>();
        var upload = Substitute.For<IFormFile>();
        upload.Length.Returns(100 * 1024 + 1);
        var page = new ProfilePictureModel(service, null!, null!)
        {
            Input = new ProfilePictureInput { ProfilePicture = upload },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        (await page.OnPostAsync()).Should().BeOfType<PageResult>();

        page.ModelState.Keys.Should().Equal("Input.ProfilePicture");
        page.ModelState["Input.ProfilePicture"]!.Errors.Should().ContainSingle()
            .Which.ErrorMessage.Should().Be("The uploaded file is too large. Maximum allowed size is 100KB.");
        await service.DidNotReceive().CreateProfilePictureAsync(Arg.Any<SampleUser>(), Arg.Any<Stream>(), Arg.Any<long>());
    }

    [Fact]
    public async Task Rejected_Picture_Should_Show_Safe_Field_Guidance_Without_Refreshing_SignIn()
    {
        using var users = CreateUserManager<SampleUser>();
        var signIn = CreateSignInManager(users);
        var user = new SampleUser { Id = "user" };
        users.GetUserAsync(Arg.Any<ClaimsPrincipal>()).Returns(user);
        var service = Substitute.For<IProfilePictureService>();
        service.CreateProfilePictureAsync(user, Arg.Any<Stream>(), 100 * 1024)
            .Returns(Task.FromException(ExceptionFor.Validation("private-storage-diagnostic")));
        using var content = new MemoryStream([0x01]);
        var page = new ProfilePictureModel(service, users, signIn)
        {
            Input = new ProfilePictureInput { ProfilePicture = new FormFile(content, 0, content.Length, "Input.ProfilePicture", "image.jpg") },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        (await page.OnPostAsync()).Should().BeOfType<PageResult>();

        page.ModelState.Keys.Should().Equal("Input.ProfilePicture");
        page.ModelState["Input.ProfilePicture"]!.Errors.Should().ContainSingle()
            .Which.ErrorMessage.Should().Be("Please upload a valid JPEG image no larger than 100KB.")
            .And.NotContain("private-storage-diagnostic");
        await service.Received(1).CreateProfilePictureAsync(user, Arg.Any<Stream>(), 100 * 1024);
        await signIn.DidNotReceive().RefreshSignInAsync(Arg.Any<SampleUser>());
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Invalid_Razor_ModelState_Should_Remain_A_Page_Result_Even_For_Htmx(bool htmx)
    {
        var http = new DefaultHttpContext();
        if (htmx) http.Request.Headers["HX-Request"] = "true";
        var page = new ProfilePictureModel(null!, null!, null!)
        {
            Input = new ProfilePictureInput { ProfilePicture = Substitute.For<IFormFile>() },
            PageContext = new PageContext { HttpContext = http }
        };
        page.ModelState.AddModelError("Input.ProfilePicture", "Choose a picture.");

        (await page.OnPostAsync()).Should().BeOfType<PageResult>();

        page.ModelState["Input.ProfilePicture"]!.Errors.Should().ContainSingle()
            .Which.ErrorMessage.Should().Be("Choose a picture.");
        http.Response.StatusCode.Should().Be(200);
        http.Response.ContentType.Should().BeNull();
    }

    [Fact]
    public async Task Enrollment_Should_Route_A_Missing_Account_To_Logout()
    {
        using var users = CreateUserManager<SampleUser>();
        var http = new DefaultHttpContext { User = CreatePrincipal() };
        users.GetUserAsync(http.User).Returns((SampleUser?)null);
        var page = new EnableAuthenticator(CreateSignInManager(users), CreateAuthorizationOptions(), AuthenticationClaimConfig.Default)
        {
            PageContext = new PageContext { HttpContext = http }
        };

        (await page.OnPostVerifyAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Logout);
    }

    [Fact]
    public async Task ForgotPassword_Should_Clear_An_Unread_Receipt_When_Mail_Is_Unavailable()
    {
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();
        await CompleteMailAsync(provider);
        var forgot = new ForgotPasswordModel
        {
            Email = "owner@example.test", Requested = true,
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { RequestServices = provider } }
        };

        forgot.OnPost().Should().BeOfType<PageResult>();
        forgot.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        forgot.Requested.Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Resend_Should_Use_The_Host_Confirmation_Endpoint_And_Include_Password_Setup(bool confirmed)
    {
        const string email = "owner@example.test";
        using var users = CreateUserManager<SampleUser>();
        var user = new SampleUser { Email = email };
        users.FindByEmailAsync(email).Returns(user);
        users.GetEmailAsync(user).Returns(email);
        users.IsEmailConfirmedAsync(user).Returns(confirmed);
        users.SupportsUserPassword.Returns(true);
        users.HasPasswordAsync(user).Returns(false);
        users.GeneratePasswordResetTokenAsync(user).Returns("setup-token");
        var confirmation = Substitute.For<IIdentityConfirmationService>();
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var services = new ServiceCollection().AddSingleton(users).AddSingleton(confirmation).AddSingleton(sender);
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();
        var page = new ResendConfirmationEmailModel
        {
            Email = email,
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { RequestServices = provider } }
        };

        page.OnPost().Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.ResendConfirmationEmail);
        await CompleteMailAsync(provider);

        await sender.Received(confirmed ? 1 : 0).SendPasswordResetCodeAsync(user, email, Arg.Any<string>());
        await confirmation.Received(confirmed ? 0 : 1).SendConfirmationEmailAsync(user, users, Arg.Any<HttpContext>(),
            Get.Endpoint.User.Identity.RegisterController.ConfirmEmail, email);
    }
}
