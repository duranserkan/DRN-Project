using System.Globalization;
using System.Text;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Utils.Testing;
using static DRN.Framework.Testing.Providers.IdentityManagerSubstitutes;
using static DRN.Test.Unit.Tests.Sample.Identity.SampleIdentityTestSupport;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Sample.Application.Services.SampleIdentity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Controllers.User;
using Sample.Hosted.Helpers;
using Sample.Hosted.Identity;
using Sample.Hosted.Pages.System;
using Sample.Hosted.Pages.User;
using Sample.Hosted.Pages.User.Profile;
using Sample.Hosted.Settings;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Unit.Tests.Sample.Pages.User;

public class IdentityPagesUnitTests
{
    private const string RegistrationReceipt = "Check your inbox for account instructions. If you still need a confirmation link, you can request another.";
    private const string SetupReceipt = "If setup instructions are available for this address, follow the link in your email to continue.";

    [Fact]
    public async Task Login_Should_Send_Confirmation_To_The_Stored_Address_Through_The_Host_Endpoint()
    {
        var credentials = CredentialsProvider.Credentials;
        const string stored = "stored@example.com";
        using var users = CreateUserManager<SampleUser>();
        var signIn = CreateSignInManager(users);
        var user = new SampleUser { Id = "user-1", Email = stored };
        users.FindByEmailAsync(credentials.EmailAddress).Returns(user);
        users.FindByEmailAsync(stored).Returns(user);
        users.GetEmailAsync(user).Returns(stored);
        users.CheckPasswordAsync(user, credentials.Password).Returns(true);
        users.IsEmailConfirmedAsync(user).Returns(false);
        signIn.Options.SignIn.RequireConfirmedEmail = true;
        signIn.CanSignInAsync(user).Returns(false);
        var confirmation = Substitute.For<IIdentityConfirmationService>();
        var services = new ServiceCollection().AddSingleton(users).AddSingleton(confirmation);
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider, RequestAborted = TestContext.Current.CancellationToken };
        var model = new LoginModel(signIn, Options.Create(new AuthorizationOptions()), TimeProvider.System, AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = credentials.EmailAddress, Password = credentials.Password },
            PageContext = new PageContext { HttpContext = http }
        };

        (await model.OnPostAsync()).Should().BeOfType<PageResult>();

        confirmation.ReceivedCalls().Should().BeEmpty();
        await CompleteMailAsync(provider);
        await users.Received(1).FindByEmailAsync(stored);
        await confirmation.Received(1).SendConfirmationEmailAsync(user, users, Arg.Any<HttpContext>(),
            Get.Endpoint.User.Identity.RegisterController.ConfirmEmail, stored);
        await confirmation.ReceivedWithAnyArgs(1).SendConfirmationEmailAsync<SampleUser>(default!, default!, default!, default!, default!);
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Register_Should_Return_The_Same_Acknowledgement_For_New_And_Existing_Accounts(bool duplicate)
    {
        using var users = CreateUserManager<SampleUser>();
        const string email = "newuser@example.com";
        var admins = Substitute.For<IUserAdminRepository>();
        var creation = duplicate ? IdentityResult.Failed(users.ErrorDescriber.DuplicateEmail(email)) : IdentityResult.Success;
        var cancellationToken = TestContext.Current.CancellationToken;
        admins.CreateRegistrationAsync(Arg.Any<SampleUser>(), cancellationToken).Returns(creation);
        users.GetEmailAsync(Arg.Any<SampleUser>()).Returns(email);
        var recipient = new SampleUser { Email = email, UserName = email };
        users.FindByEmailAsync(email).Returns(recipient);
        var confirmation = Substitute.For<IIdentityConfirmationService>();
        var services = new ServiceCollection().AddSingleton(users).AddSingleton(confirmation);
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider, RequestAborted = cancellationToken };
        var initialAdmin = new InitialAdminRegistration(new IdentityConfig(), admins, users);
        var model = new RegisterModel(initialAdmin)
        {
            Input = new RegisterInput { Email = email },
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };

        var result = await model.OnPostAsync();

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Login);
        model.TempData[Get.TempDataKeys.StatusMessage].Should().Be(RegistrationReceipt);
        http.Features.Get<IdentityMailReservation>().Should().BeNull();
        await admins.Received(1).CreateRegistrationAsync(
            Arg.Is<SampleUser>(user => user.Email == email && user.UserName == email && user.PasswordHash == null), cancellationToken);
        await CompleteMailAsync(provider);
        if (duplicate)
        {
            await users.DidNotReceiveWithAnyArgs().FindByEmailAsync(default!);
            await confirmation.DidNotReceiveWithAnyArgs().SendConfirmationEmailAsync<SampleUser>(default!, default!, default!, default!, default!);
        }
        else
        {
            await users.ReceivedWithAnyArgs(1).FindByEmailAsync(default!);
            await confirmation.Received(1).SendConfirmationEmailAsync(recipient, users, Arg.Any<HttpContext>(),
                Get.Endpoint.User.Identity.RegisterController.ConfirmEmail, email);
        }
    }

    [Theory]
    [DataInlineUnit("operator@example.test")]
    [DataInlineUnit("another@example.test")]
    [DataInlineUnit((string?)null)]
    public async Task Register_Should_Acknowledge_The_Reserved_Address_And_Send_Only_For_The_Owning_Account(string? storedEmail)
    {
        const string email = "operator@example.test";
        using var users = CreateUserManager<SampleUser>();
        var reservedUser = new SampleUser { Id = "admin-1", Email = storedEmail, UserName = email };
        var admins = Substitute.For<IUserAdminRepository>();
        var cancellationToken = TestContext.Current.CancellationToken;
        admins.GetOrCreateInitialUserAsync(email, cancellationToken).Returns(reservedUser);
        users.GetEmailAsync(reservedUser).Returns(storedEmail);
        users.IsEmailConfirmedAsync(reservedUser).Returns(false);
        users.FindByEmailAsync(email).Returns(reservedUser);
        var confirmation = Substitute.For<IIdentityConfirmationService>();
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var services = new ServiceCollection().AddSingleton(users).AddSingleton(confirmation).AddSingleton(sender);
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider, RequestAborted = cancellationToken };
        var initialAdmin = new InitialAdminRegistration(new IdentityConfig { InitialSystemAdminEmail = email }, admins, users);
        var model = new RegisterModel(initialAdmin)
        {
            Input = new RegisterInput { Email = email },
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };

        (await model.OnPostAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Login);
        model.TempData[Get.TempDataKeys.StatusMessage].Should().Be(RegistrationReceipt);
        await admins.Received(1).GetOrCreateInitialUserAsync(email, cancellationToken);
        await users.Received(1).GetEmailAsync(reservedUser);
        await admins.DidNotReceiveWithAnyArgs().CreateRegistrationAsync(default!, cancellationToken);
        await users.DidNotReceiveWithAnyArgs().CreateAsync(default!);
        await users.DidNotReceiveWithAnyArgs().CreateAsync(default!, default!);
        await admins.DidNotReceiveWithAnyArgs().GrantInitialSystemAdminAsync(default!, cancellationToken);
        confirmation.ReceivedCalls().Should().BeEmpty();
        await CompleteMailAsync(provider);
        sender.ReceivedCalls().Should().BeEmpty();
        if (storedEmail != email)
        {
            await users.DidNotReceiveWithAnyArgs().IsEmailConfirmedAsync(default!);
            await users.DidNotReceiveWithAnyArgs().FindByEmailAsync(default!);
            confirmation.ReceivedCalls().Should().BeEmpty();
            return;
        }

        await confirmation.Received(1).SendConfirmationEmailAsync(reservedUser, users, Arg.Any<HttpContext>(),
            Get.Endpoint.User.Identity.RegisterController.ConfirmEmail, email);
    }

    [Theory]
    [DataInlineUnit("", "operator@example.test", false, false, null)]
    [DataInlineUnit("operator@example.test", "operator@example.test", true, false, "operator@example.test")]
    [DataInlineUnit("other@example.test", "operator@example.test", false, true, null)]
    [DataInlineUnit("  Operator@example.test  ", "  operator@example.test  ", false, true, "Operator@example.test")]
    public async Task Setup_Should_Acknowledge_All_Addresses_And_Look_Up_Only_The_Configured_Match(
        string configuredEmail, string submittedEmail, bool completed, bool formOpen, string? expectedLookup)
    {
        using var users = CreateUserManager<SampleUser>();
        var admins = Substitute.For<IUserAdminRepository>();
        var cancellationToken = TestContext.Current.CancellationToken;
        admins.IsInitialSetupCompleteAsync(cancellationToken).Returns(completed);
        var initialAdmin = new InitialAdminRegistration(new IdentityConfig { InitialSystemAdminEmail = configuredEmail }, admins, users);
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider, RequestAborted = cancellationToken };
        var model = new SetupModel(initialAdmin)
        {
            Email = submittedEmail,
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };

        if (formOpen)
            (await model.OnGetAsync()).Should().BeOfType<PageResult>();
        else
            (await model.OnGetAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.Root.Home);
        (await model.OnPostAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Login);
        model.TempData[Get.TempDataKeys.StatusMessage].Should().Be(SetupReceipt);
        if (expectedLookup == null)
            await admins.DidNotReceiveWithAnyArgs().GetOrCreateInitialUserAsync(default!, cancellationToken);
        else
            await admins.Received(1).GetOrCreateInitialUserAsync(expectedLookup, cancellationToken);
        await admins.DidNotReceiveWithAnyArgs().CreateRegistrationAsync(default!, cancellationToken);
        await admins.DidNotReceiveWithAnyArgs().GrantInitialSystemAdminAsync(default!, cancellationToken);
    }

    [Fact]
    public async Task Suppressed_Setup_Should_Acknowledge_The_Reserved_Address_Without_Accessing_The_Account()
    {
        const string email = "operator@example.test";
        using var users = CreateUserManager<SampleUser>();
        var admins = Substitute.For<IUserAdminRepository>();
        var initialAdmin = new InitialAdminRegistration(new IdentityConfig { InitialSystemAdminEmail = email }, admins, users);
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        services.Configure<IdentityConfirmationOptions>(options => options.ResendTenantRouteParameter = "tenant");
        await using var provider = services.BuildServiceProvider();
        var cancellationToken = TestContext.Current.CancellationToken;
        var http = new DefaultHttpContext { RequestServices = provider, RequestAborted = cancellationToken };
        var model = new SetupModel(initialAdmin)
        {
            Email = email,
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };

        (await model.OnPostAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Login);

        model.TempData[Get.TempDataKeys.StatusMessage].Should().Be(SetupReceipt);
        http.Features.Get<IdentityMailReservation>().Should().BeNull();
        await admins.DidNotReceiveWithAnyArgs().GetOrCreateInitialUserAsync(default!, cancellationToken);
        await admins.DidNotReceiveWithAnyArgs().GrantInitialSystemAdminAsync(default!, cancellationToken);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Setup_Should_Coalesce_Pending_Instructions_And_Log_Cooldown_Only_After_Delivery(bool confirmed)
    {
        const string email = "operator@example.test";
        using var users = CreateUserManager<SampleUser>();
        var user = new SampleUser { Email = email };
        var admins = Substitute.For<IUserAdminRepository>();
        var cancellationToken = TestContext.Current.CancellationToken;
        admins.GetOrCreateInitialUserAsync(email, cancellationToken).Returns(user);
        users.GetEmailAsync(user).Returns(email);
        users.FindByEmailAsync(email).Returns(user);
        users.IsEmailConfirmedAsync(user).Returns(confirmed);
        users.GeneratePasswordResetTokenAsync(user).Returns("reset-token");
        var initialAdmin = new InitialAdminRegistration(new IdentityConfig { InitialSystemAdminEmail = email }, admins, users);
        var confirmation = Substitute.For<IIdentityConfirmationService>();
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var services = new ServiceCollection().AddSingleton(users).AddSingleton(confirmation).AddSingleton(sender);
        services.AddSingleton<TimeProvider>(new TestTimeProvider());
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();
        using var settings = SettingsProvider.Development();

        await SubmitAsync(delivered: false);
        await SubmitAsync(delivered: false);

        // The next lookup in the FIFO queue starts after the first recipient leaves the pending set.
        const string next = "missing@example.test";
        var lookup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        users.FindByEmailAsync(next).Returns(_ =>
        {
            lookup.TrySetResult();
            return Task.FromResult<SampleUser?>(null);
        });
        var request = new DefaultHttpContext { RequestServices = provider, RequestAborted = cancellationToken };
        IdentityEmailDelivery.QueuePasswordResetCode<SampleUser>(request, next).Should().Be(IdentityEmailAdmission.Acknowledged);
        await CompleteMailAsync(provider, async () =>
        {
            await lookup.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            await SubmitAsync(delivered: true);
        });

        if (confirmed)
        {
            await sender.Received(1).SendPasswordResetCodeAsync(user, email, Arg.Any<string>());
            confirmation.ReceivedCalls().Should().BeEmpty();
            return;
        }

        sender.ReceivedCalls().Should().BeEmpty();
        await confirmation.Received(1).SendConfirmationEmailAsync(user, users, Arg.Any<HttpContext>(),
            Get.Endpoint.User.Identity.RegisterController.ConfirmEmail, email);

        async Task SubmitAsync(bool delivered)
        {
            var http = new DefaultHttpContext { RequestServices = provider, RequestAborted = cancellationToken };
            var log = new ScopedLog(settings);
            http.Features.Set<IScopedLog>(log);
            var model = new SetupModel(initialAdmin)
            {
                Email = email,
                PageContext = new PageContext { HttpContext = http },
                TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
            };

            (await model.OnPostAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Login);
            model.TempData[Get.TempDataKeys.StatusMessage].Should().Be(SetupReceipt);
            var logs = log.GetLogs();
            if (delivered) logs["IdentityMailSuppressionReason"].Should().Be("RecipientCooldown");
            else logs.Should().NotContainKey("IdentityMailSuppressionReason");
            logs.Should().NotContainKey("RegistrationFailure");
            log.HasWarning.Should().BeFalse();
        }
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Instruction_Failures_Should_Preserve_The_Acknowledgement_And_Record_Safe_Diagnostics(bool storeFailure)
    {
        const string email = "operator@example.test";
        using var users = CreateUserManager<SampleUser>();
        var admins = Substitute.For<IUserAdminRepository>();
        var config = new IdentityConfig { InitialSystemAdminEmail = storeFailure ? email : null };
        var initialAdmin = new InitialAdminRegistration(config, admins, users);
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider, RequestAborted = TestContext.Current.CancellationToken };
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        http.Features.Set<IScopedLog>(log);
        var pageContext = new PageContext { HttpContext = http };
        var tempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>());
        IActionResult result;
        if (storeFailure)
        {
            admins.GetOrCreateInitialUserAsync(email, http.RequestAborted).Returns(Task.FromException<SampleUser?>(new InvalidOperationException(email)));
            var model = new SetupModel(initialAdmin) { Email = email, PageContext = pageContext, TempData = tempData };
            result = await model.OnPostAsync();
        }
        else
        {
            admins.CreateRegistrationAsync(Arg.Any<SampleUser>(), http.RequestAborted).Returns(async _ =>
            {
                // The worker stops after admission and the account write can no longer be undone.
                await CompleteMailAsync(provider);
                return IdentityResult.Success;
            });
            users.GetEmailAsync(Arg.Any<SampleUser>()).Returns(email);
            var model = new RegisterModel(initialAdmin)
            {
                Input = new RegisterInput { Email = email },
                PageContext = pageContext,
                TempData = tempData
            };
            result = await model.OnPostAsync();
        }

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Login);
        tempData[Get.TempDataKeys.StatusMessage].Should().Be(storeFailure ? SetupReceipt : RegistrationReceipt);
        var logs = log.GetLogs();
        logs["RegistrationStage"].Should().Be(storeFailure ? "AccountStore" : "QueueAdmission");
        logs["RegistrationFailure"].Should().Be(storeFailure ? "AccountAccessFailed" : "AdmissionRejected");
        logs.Should().NotContainKey("SmtpDeliveryStage");
        System.Text.Json.JsonSerializer.Serialize(logs).Should().NotContain(email);
    }

    [Fact]
    public async Task Registration_And_Setup_Should_Return_503_Before_Account_Access_When_Mail_Is_Unavailable()
    {
        using var users = CreateUserManager<SampleUser>();
        var collection = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(collection);
        await using var services = collection.BuildServiceProvider();
        await CompleteMailAsync(services);
        var admins = Substitute.For<IUserAdminRepository>();
        var initialAdmin = new InitialAdminRegistration(new IdentityConfig { InitialSystemAdminEmail = "operator@example.test" }, admins, users);
        var cancellationToken = TestContext.Current.CancellationToken;
        var pageHttp = new DefaultHttpContext { RequestServices = services, RequestAborted = cancellationToken };
        var registerPage = new RegisterModel(initialAdmin)
        {
            Input = new RegisterInput { Email = "blocked@example.test" },
            PageContext = new PageContext { HttpContext = pageHttp },
            TempData = new TempDataDictionary(pageHttp, Substitute.For<ITempDataProvider>())
        };

        var pageResult = await registerPage.OnPostAsync();

        pageResult.Should().BeOfType<PageResult>();
        registerPage.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        registerPage.ModelState[string.Empty]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Contain("temporarily unavailable");
        await admins.DidNotReceiveWithAnyArgs().CreateRegistrationAsync(default!, cancellationToken);

        var controller = new SampleIdentityRegisterController(initialAdmin)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services, RequestAborted = cancellationToken } }
        };
        var apiResult = await controller.Register(new() { Email = "blocked@example.test" });
        apiResult.Should().BeOfType<StatusCodeHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        await admins.DidNotReceiveWithAnyArgs().CreateRegistrationAsync(default!, cancellationToken);

        var setup = new SetupModel(initialAdmin)
        {
            Email = "operator@example.test",
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { RequestServices = services, RequestAborted = cancellationToken } }
        };
        (await setup.OnPostAsync()).Should().BeOfType<PageResult>();
        setup.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        await admins.DidNotReceiveWithAnyArgs().GetOrCreateInitialUserAsync(default!, cancellationToken);
    }

    [Fact]
    public async Task Confirmation_Should_Use_The_Host_Registration_Policy()
    {
        using var users = CreateUserManager<SampleUser>();
        var admins = Substitute.For<IUserAdminRepository>();
        var user = new SampleUser { Id = "u-confirm", Email = "user@example.test" };
        users.FindByIdAsync(user.Id).Returns(user);
        users.IsEmailConfirmedAsync(user).Returns(false);
        users.GetEmailAsync(user).Returns("user@example.test");
        var cancellationToken = TestContext.Current.CancellationToken;
        admins.ConfirmRegistrationAsync(user, "valid-code", cancellationToken).Returns(IdentityResult.Success);
        var collection = new ServiceCollection().AddSingleton(CreateSignInManager(users));
        IdentityEmailDelivery.RegisterResendQueue(collection);
        await using var services = collection.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services, RequestAborted = cancellationToken };
        var controller = new SampleIdentityRegisterController(new InitialAdminRegistration(new IdentityConfig(), admins, users))
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };

        var result = await controller.ApplyConfirmation(user.Id, WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes("valid-code")), null);

        result.Should().BeOfType<ContentHttpResult>();
        await admins.Received(1).ConfirmRegistrationAsync(user, "valid-code", cancellationToken);
    }

    [Theory]
    [DataInlineUnit(typeof(RegisterModel), nameof(RegisterModel.Input))]
    [DataInlineUnit(typeof(ForgotPasswordModel), nameof(ForgotPasswordModel.Email))]
    [DataInlineUnit(typeof(ResetPasswordModel), nameof(ResetPasswordModel.Input))]
    [DataInlineUnit(typeof(SetupModel), nameof(SetupModel.Email))]
    [DataInlineUnit(typeof(ProfileEditModel), nameof(ProfileEditModel.Input))]
    public void Account_Pages_Should_Require_Form_Input(Type page, string property) =>
        page.GetProperty(property)!.GetCustomAttribute<FromFormAttribute>().Should().NotBeNull();

    [Theory]
    [DataInlineUnit(false, null)]
    [DataInlineUnit(true, null)]
    [DataInlineUnit(true, MfaClaimValues.MfaInProgress)]
    public async Task Logout_Should_Clear_Attempts_And_Sign_Out_Only_Authenticated_Users(bool authenticated, string? mfaState)
    {
        using var users = CreateUserManager<SampleUser>();
        var signIn = CreateSignInManager(users);
        var context = new DefaultHttpContext { Request = { Scheme = "https" } };
        if (authenticated) context.User = CreatePrincipal(mfaState);
        var cookies = Substitute.For<IResponseCookies>();
        var feature = Substitute.For<IResponseCookiesFeature>();
        feature.Cookies.Returns(cookies);
        context.Features.Set(feature);
        var logout = new LogoutModel(signIn) { PageContext = new PageContext { HttpContext = context } };

        var result = await logout.OnPostAsync();

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.Root.HomeAnonymous);
        await signIn.Received(authenticated ? 1 : 0).SignOutAsync();
        cookies.Received(1).Delete("InvalidCodeAttempts", Arg.Is<CookieOptions>(options =>
            options.IsEssential && options.HttpOnly && options.Secure && options.SameSite == SameSiteMode.Strict));
    }

    [Theory]
    [DataInlineUnit]
    public async Task Profile_Edit_Should_Show_A_Rejected_Phone_Change_Without_Changing_The_Session(DrnTestContextUnit services)
    {
        services.ServiceCollection.AddLogging().AddMvcCore().AddDataAnnotations();
        using var users = CreateUserManager<SampleUser>();
        var signIn = CreateSignInManager(users);
        signIn.Options.SignIn.RequireConfirmedPhoneNumber = true;
        var service = Substitute.For<IUserProfileService>();
        var http = new DefaultHttpContext { User = CreatePrincipal(), RequestServices = services };
        var page = new TestProfileEditModel(service, signIn)
        {
            PageContext = new PageContext { HttpContext = http }
        };
        await page.BindProfileAsync("true", "");
        var user = new SampleUser { PhoneNumber = "+15551234567", PhoneNumberConfirmed = true };
        var error = new IdentityError { Code = "PhoneChangeRequiresVerification", Description = "A confirmed number is required." };
        service.UpdateUserAsync(page.Input, http.User).Returns(new UserProfileEditResult(IdentityResult.Failed(error), user));

        (await page.OnPostAsync()).Should().BeOfType<PageResult>();

        page.ModelState[string.Empty]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(error.Description);
        await signIn.DidNotReceive().SignOutAsync();
        await signIn.DidNotReceive().RefreshSignInAsync(Arg.Any<SampleUser>());
    }

    [Theory]
    [DataInlineUnit("true", null, "+15551234567", "+15551234567")]
    [DataInlineUnit("false", "+15557654321", "", null)]
    [DataInlineUnit("true", null, "", null)]
    [DataInlineUnit("false", "+15557654321", null, "+15557654321")]
    [DataInlineUnit("true", "+15557654321", "+15557654321", "+15557654321")]
    [DataInlineUnit(null, null, "+15551234567", "+15551234567")]
    public async Task Profile_Edit_Should_Require_Slim_UI_And_Sign_Out_Only_When_The_Phone_Changes(
        DrnTestContextUnit services, string? slimUi, string? currentPhone, string? phone, string? expectedPhone)
    {
        services.ServiceCollection.AddLogging().AddMvcCore().AddDataAnnotations();
        using var users = CreateUserManager<SampleUser>();
        var signIn = CreateSignInManager(users);
        var service = Substitute.For<IUserProfileService>();
        var http = new DefaultHttpContext { User = CreatePrincipal(), RequestServices = services };
        var user = new SampleUser { Id = "user-1" };
        users.GetUserIdAsync(user).Returns(user.Id);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        http.Features.Set<IScopedLog>(log);
        var model = new TestProfileEditModel(service, signIn)
        {
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };
        await model.BindProfileAsync(slimUi, phone);
        model.Input.ToUserProfileModel(currentPhone).PhoneNumber.Should().Be(expectedPhone);
        var changePhone = currentPhone != expectedPhone;
        service.UpdateUserAsync(model.Input, http.User).Returns(
            new UserProfileEditResult(IdentityResult.Success, user) { RequiresNewSignIn = changePhone });

        var result = await model.OnPostAsync();

        if (slimUi == null)
        {
            result.Should().BeOfType<BadRequestObjectResult>();
            await service.DidNotReceive().UpdateUserAsync(Arg.Any<UserProfileEditModel>(), http.User);
            await signIn.DidNotReceive().SignOutAsync();
            await signIn.DidNotReceive().RefreshSignInAsync(user);
            return;
        }

        model.Input.SlimUI.Should().Be(bool.Parse(slimUi));
        var redirect = result.Should().BeOfType<RedirectToPageResult>().Which;
        if (changePhone)
        {
            redirect.PageName.Should().Be(Get.Page.User.Login);
            await signIn.Received(1).SignOutAsync();
            http.User.Identity!.IsAuthenticated.Should().BeFalse();
            await signIn.DidNotReceive().RefreshSignInAsync(user);
            model.TempData[Get.TempDataKeys.StatusMessage].Should().BeOfType<string>().Which.Should().Contain("Sign in again");
            log.EventReason.Should().Be("phone_number_changed");
        }
        else
        {
            redirect.PageName.Should().Be(Get.Page.User.Profile.Details);
            await signIn.DidNotReceive().SignOutAsync();
            await signIn.Received(1).RefreshSignInAsync(user);
        }
    }

    [Theory]
    [DataInlineUnit(0.5, 1, "1 minute")]
    [DataInlineUnit(1.0, 1, "1 minute")]
    [DataInlineUnit(5.0, 5, "5 minutes")]
    public void Lockout_OnGet_Should_Read_IdentityOptions_And_Format_Singular_Or_Plural_Duration(
        double configuredMinutes, int expectedMinutes, string expectedText)
    {
        var options = Options.Create(new IdentityOptions
        {
            Lockout = new LockoutOptions { DefaultLockoutTimeSpan = TimeSpan.FromMinutes(configuredMinutes) }
        });
        var model = new LockoutModel(options);

        model.OnGet();

        model.LockoutMinutes.Should().Be(expectedMinutes);
        model.LockoutDurationText.Should().Be(expectedText);
    }

    [Fact]
    public void Hosted_Identity_PageModels_Should_Initialize_Bound_Inputs_NonNull()
    {
        var register = new RegisterModel(null!);
        var profileEdit = new ProfileEditModel(Substitute.For<IUserProfileService>(), null!);
        var profilePicture = new ProfilePictureModel(Substitute.For<IProfilePictureService>(), null!, null!);

        register.Input.Should().NotBeNull();
        profileEdit.Input.Should().NotBeNull();
        profilePicture.Input.Should().NotBeNull();
    }

    private sealed class TestProfileEditModel(IUserProfileService service, SignInManager<SampleUser> signInManager)
        : ProfileEditModel(service, signInManager)
    {
        public async Task BindProfileAsync(string? slimUi, string? phone)
        {
            var fields = new Dictionary<string, StringValues>();
            if (phone != null) fields["Input.PhoneNumber"] = phone;
            if (slimUi != null) fields["Input.SlimUI"] = slimUi;
            var form = new FormValueProvider(BindingSource.Form, new FormCollection(fields), CultureInfo.InvariantCulture);
            (await TryUpdateModelAsync(Input, nameof(Input), form)).Should().BeTrue();
        }
    }
}
