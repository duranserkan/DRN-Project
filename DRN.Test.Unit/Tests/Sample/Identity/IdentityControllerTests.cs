using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Controllers.User;
using Sample.Hosted.Helpers;
using Sample.Hosted.Identity;
using Sample.Hosted.Settings;
using static DRN.Framework.Testing.Providers.IdentityManagerSubstitutes;
using static DRN.Test.Unit.Tests.Sample.Identity.SampleIdentityTestSupport;

namespace DRN.Test.Unit.Tests.Sample.Identity;

public class IdentityControllerTests
{
    [Fact]
    public void Password_Controller_Should_Not_Allow_Anonymous_Access_At_Class_Level()
    {
        typeof(SampleIdentityPasswordController).GetCustomAttribute<AllowAnonymousAttribute>(inherit: true).Should().BeNull();
    }

    [Fact]
    public async Task Suppressed_Registration_Should_Acknowledge_Without_Creating_An_Account()
    {
        using var users = CreateUserManager<SampleUser>();
        var admins = Substitute.For<IUserAdminRepository>();
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        // A missing tenant suppresses admission without depending on the caller quota.
        services.Configure<IdentityConfirmationOptions>(options => options.ResendTenantRouteParameter = "tenant");
        await using var provider = services.BuildServiceProvider();
        var controller = CreateRegistrationController(provider, admins, users);

        (await controller.Register(new() { Email = "new@example.org" })).Should().BeOfType<Ok>();

        controller.HttpContext.Features.Get<IdentityMailReservation>().Should().BeNull();
        await admins.DidNotReceiveWithAnyArgs().CreateRegistrationAsync(default!, TestContext.Current.CancellationToken);
        await users.DidNotReceive().CreateAsync(Arg.Any<SampleUser>());
    }

    [Theory]
    [DataInlineUnit("stored@example.com")]
    [DataInlineUnit((string?)null)]
    public async Task Register_Should_Use_Only_The_Persisted_Recipient(string? storedEmail)
    {
        const string submitted = "input@example.com";
        using var users = CreateUserManager<SampleUser>();
        var admins = Substitute.For<IUserAdminRepository>();
        var cancellationToken = TestContext.Current.CancellationToken;
        admins.CreateRegistrationAsync(Arg.Any<SampleUser>(), cancellationToken).Returns(IdentityResult.Success);
        users.GetEmailAsync(Arg.Any<SampleUser>()).Returns(storedEmail);
        var recipient = new SampleUser { Email = storedEmail };
        if (storedEmail != null) users.FindByEmailAsync(storedEmail).Returns(recipient);
        var confirmation = Substitute.For<IIdentityConfirmationService>();
        var services = new ServiceCollection().AddSingleton(users).AddSingleton(confirmation);
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();
        var controller = CreateRegistrationController(provider, admins, users);

        var result = await controller.Register(new() { Email = submitted });

        await admins.Received(1).CreateRegistrationAsync(Arg.Is<SampleUser>(user => user.Email == submitted), cancellationToken);
        await users.DidNotReceive().CreateAsync(Arg.Any<SampleUser>());
        await users.DidNotReceiveWithAnyArgs().CreateAsync(default!, default!);
        confirmation.ReceivedCalls().Should().BeEmpty();
        await CompleteMailAsync(provider);
        if (storedEmail == null)
        {
            result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey("MissingEmail");
            await users.DidNotReceiveWithAnyArgs().FindByEmailAsync(default!);
            confirmation.ReceivedCalls().Should().BeEmpty();
            return;
        }

        result.Should().BeOfType<Ok>();
        await users.ReceivedWithAnyArgs(1).FindByEmailAsync(default!);
        await users.Received(1).FindByEmailAsync(storedEmail);
        await confirmation.Received(1).SendConfirmationEmailAsync(recipient, users, Arg.Any<HttpContext>(),
            Get.Endpoint.User.Identity.RegisterController.ConfirmEmail, storedEmail);
    }

    [Fact]
    public async Task Registration_Should_Reject_Invalid_Account_Names_And_Hide_Duplicates_In_Mixed_Errors()
    {
        using var users = CreateUserManager<SampleUser>();
        var admins = Substitute.For<IUserAdminRepository>();
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();
        var controller = CreateRegistrationController(provider, admins, users);
        var cancellationToken = TestContext.Current.CancellationToken;

        var invalid = await controller.Register(new() { Email = "bad!name@example.com" });
        invalid.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey("InvalidEmail");
        await admins.DidNotReceiveWithAnyArgs().CreateRegistrationAsync(default!, cancellationToken);
        await users.DidNotReceive().CreateAsync(Arg.Any<SampleUser>());

        const string email = "known@example.com";
        var errors = users.ErrorDescriber;
        var policy = new IdentityError { Code = "Policy", Description = "Registration is unavailable." };
        var mixed = IdentityResult.Failed(errors.DuplicateEmail(email), policy, errors.DuplicateUserName(email));
        admins.CreateRegistrationAsync(Arg.Any<SampleUser>(), cancellationToken).Returns(mixed, IdentityResult.Failed(policy));

        var known = await controller.Register(new() { Email = email });
        controller.HttpContext.Features.Get<IdentityMailReservation>().Should().BeNull();
        var unknown = await controller.Register(new() { Email = "unknown@example.com" });
        var visible = known.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors;
        visible.Keys.Should().Equal(policy.Code);
        visible[policy.Code].Should().Equal(policy.Description);
        visible.Should().BeEquivalentTo(unknown.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors);
    }

    [Theory]
    [DataInlineUnit("Admin@example.test", false, false)]
    [DataInlineUnit("Admin@example.test", true, true)]
    [DataInlineUnit("other@example.test", false, true)]
    public async Task Email_Change_Should_Reserve_The_Initial_Admin_Address_Until_Setup_Completes(
        string destination, bool completed, bool allowed)
    {
        using var users = CreateUserManager<SampleUser>();
        var admins = Substitute.For<IUserAdminRepository>();
        var cancellationToken = TestContext.Current.CancellationToken;
        admins.IsInitialSetupCompleteAsync(cancellationToken).Returns(completed);
        var config = new IdentityConfig { InitialSystemAdminEmail = "admin@example.test" };
        using var provider = new ServiceCollection().AddSingleton(new InitialAdminRegistration(config, admins, users)).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider, RequestAborted = cancellationToken };
        var controller = new ManagementProbeController { ControllerContext = new ControllerContext { HttpContext = http } };

        (await controller.AllowsChangeAsync(destination)).Should().Be(allowed);
    }

    private static SampleIdentityRegisterController CreateRegistrationController(IServiceProvider provider,
        IUserAdminRepository admins, UserManager<SampleUser> users)
    {
        var http = new DefaultHttpContext { RequestServices = provider, RequestAborted = TestContext.Current.CancellationToken };
        return new SampleIdentityRegisterController(new InitialAdminRegistration(new IdentityConfig(), admins, users))
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
    }

    private sealed class ManagementProbeController : SampleIdentityManagementController
    {
        public Task<bool> AllowsChangeAsync(string address) => CanSendEmailChangeAsync(address);
    }
}
