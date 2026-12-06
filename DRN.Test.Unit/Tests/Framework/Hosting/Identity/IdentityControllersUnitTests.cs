using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sample.Hosted.Controllers.User;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using IdentitySignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public class IdentityControllersUnitTests
{
    [Fact]
    public void Password_Recovery_Should_Allow_Anonymous_Access_Only_On_Recovery_Actions()
    {
        typeof(IdentityPasswordControllerBase<>).GetCustomAttribute<ApiControllerAttribute>().Should().NotBeNull();
        typeof(SampleIdentityPasswordController).GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
        typeof(SampleIdentityPasswordController).GetMethod(nameof(SampleIdentityPasswordController.Reset))!
            .GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull();
        typeof(SampleIdentityPasswordController).GetMethod(nameof(SampleIdentityPasswordController.Forgot))!
            .GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull();

        AssertValidationProblem400Metadata(typeof(IdentityPasswordControllerBase<>), nameof(IdentityPasswordControllerBase<SampleUser>.Reset));
        AssertValidationProblem400Metadata(typeof(IdentityPasswordControllerBase<>), nameof(IdentityPasswordControllerBase<SampleUser>.Forgot));
        AssertValidationProblem400Metadata(typeof(IdentityRegisterControllerBase<>), nameof(IdentityRegisterControllerBase<SampleUser>.ResendConfirmationEmail));
    }

    [Theory]
    [DataInlineUnit("stored@example.com")]
    [DataInlineUnit((string?)null)]
    public async Task Register_Should_Use_Only_The_Persisted_Recipient(DrnTestContextUnit services, string? storedEmail)
    {
        using var users = CreateUserManager();
        var store = Substitute.For<IUserEmailStore<SampleUser>>();
        var confirmation = Substitute.For<IIdentityConfirmationService>();
        services.ServiceCollection.AddSingleton(CreateSignInManager(users));
        services.ServiceCollection.AddSingleton<IUserStore<SampleUser>>(store);
        services.ServiceCollection.AddSingleton(confirmation);
        ScopeContext.InitializeForTest(services);
        users.SupportsUserEmail.Returns(true);
        users.CreateAsync(Arg.Any<SampleUser>(), Arg.Any<string>()).Returns(IdentityResult.Success);
        users.GetEmailAsync(Arg.Any<SampleUser>()).Returns(storedEmail);
        var controller = new SampleIdentityRegisterController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Register(new RegisterRequest { Email = "input@example.com", Password = "Password!1" });

        if (storedEmail == null)
        {
            result.Should().BeOfType<ValidationProblem>();
            await confirmation.DidNotReceiveWithAnyArgs().SendConfirmationEmailAsync<SampleUser>(default!, default!, default!, default!, default!);
        }
        else
        {
            result.Should().BeOfType<Ok>();
            await confirmation.Received(1).SendConfirmationEmailAsync(Arg.Any<SampleUser>(), users, controller.HttpContext,
                controller.EmailEndpoint, storedEmail);
        }
    }

    [Theory]
    [DataInlineUnit]
    public async Task ResendConfirmationEmail_Should_Queue_All_Addresses_Before_Account_Lookup(DrnTestContextUnit services)
    {
        using var userManager = CreateUserManager();
        var confirmationService = Substitute.For<IIdentityConfirmationService>();
        services.ServiceCollection.AddSingleton(CreateSignInManager(userManager));
        services.ServiceCollection.AddSingleton(userManager);
        services.ServiceCollection.AddSingleton(Substitute.For<IUserStore<SampleUser>>());
        services.ServiceCollection.AddSingleton(confirmationService);
        services.ServiceCollection.AddSingleton<RegistrationEmailQueue>();
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "stored@example.com" };
        var confirmed = new SampleUser { Id = "u2", Email = "confirmed@example.com", EmailConfirmed = true };
        userManager.FindByEmailAsync("CALLER@EXAMPLE.COM").Returns(user);
        userManager.FindByEmailAsync("confirmed@example.com").Returns(confirmed);
        userManager.FindByEmailAsync("unknown@example.com").Returns((SampleUser?)null);
        userManager.IsEmailConfirmedAsync(confirmed).Returns(true);
        userManager.GetEmailAsync(user).Returns("stored@example.com");

        var httpContext = new DefaultHttpContext { RequestServices = services };
        var controller = new SampleIdentityRegisterController
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };

        string[] addresses = ["CALLER@EXAMPLE.COM", "confirmed@example.com", "unknown@example.com"];
        foreach (var address in addresses)
        {
            var result = await controller.ResendConfirmationEmail(new ResendConfirmationEmailRequest { Email = address });
            result.Should().BeOfType<Ok>();
        }
        await userManager.DidNotReceiveWithAnyArgs().FindByEmailAsync(default!);

        var tooLong = await controller.ResendConfirmationEmail(new ResendConfirmationEmailRequest { Email = new string('a', 255) });
        tooLong.Should().BeOfType<ValidationProblem>();
        var requests = services.GetRequiredService<RegistrationEmailQueue>().Requests;
        requests.Complete();
        var processed = new List<string>();
        await requests.RunAsync(async (request, _) =>
        {
            processed.Add(request.Email);
            (await request.DeliverAsync(httpContext)).Should().BeNull();
        }, Timeout.InfiniteTimeSpan);
        processed.Should().Equal(addresses);
        await confirmationService.Received(1).SendConfirmationEmailAsync(
            user, userManager, httpContext, controller.EmailEndpoint, "stored@example.com", false);
        await confirmationService.DidNotReceive().SendConfirmationEmailAsync(
            confirmed, Arg.Any<UserManager<SampleUser>>(), Arg.Any<HttpContext>(), Arg.Any<ApiEndpoint>(), Arg.Any<string>(), Arg.Any<bool>());
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("")]
    public async Task Queued_Resend_Should_Report_When_Stored_Email_Is_Empty(
        DrnTestContextUnit services, string? storedEmail)
    {
        using var userManager = CreateUserManager();
        var confirmationService = Substitute.For<IIdentityConfirmationService>();
        services.ServiceCollection.AddSingleton(userManager);
        services.ServiceCollection.AddSingleton(confirmationService);

        var user = new SampleUser { Id = "u1" };
        userManager.FindByEmailAsync("caller@example.com").Returns(user);
        userManager.GetEmailAsync(user).Returns(storedEmail);

        var http = new DefaultHttpContext { RequestServices = services };
        var queue = new RegistrationEmailQueue();
        await queue.EnqueueAsync<SampleUser>(http, "caller@example.com", new ApiEndpoint(typeof(SampleIdentityRegisterController), "ConfirmEmail"));
        queue.Requests.Complete();
        string? warning = null;
        await queue.Requests.RunAsync(async (request, _) => { warning = await request.DeliverAsync(http); }, Timeout.InfiniteTimeSpan);
        warning.Should().Contain("no stored email address");
        await confirmationService.DidNotReceiveWithAnyArgs().SendConfirmationEmailAsync<SampleUser>(
            default!, default!, default!, default!, default!, default);
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Forgot_Should_Return_Ok_After_Attempting_Stored_Email_Delivery(DrnTestContextUnit services, bool deliveryFails)
    {
        using var userManager = CreateUserManager();
        var emailSender = Substitute.For<IEmailSender<SampleUser>>();
        services.ServiceCollection.AddSingleton(userManager);
        services.ServiceCollection.AddSingleton(emailSender);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "stored@example.com" };
        userManager.FindByEmailAsync("CALLER@EXAMPLE.COM").Returns(user);
        userManager.FindByEmailAsync("unknown@example.com").Returns((SampleUser?)null);
        userManager.IsEmailConfirmedAsync(user).Returns(true);
        userManager.GetEmailAsync(user).Returns("stored@example.com");
        userManager.GeneratePasswordResetTokenAsync(user).Returns("reset-token");

        var controller = new SampleIdentityPasswordController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        if (deliveryFails)
            emailSender.SendPasswordResetCodeAsync(user, "stored@example.com", Arg.Any<string>())
                .Returns(Task.FromException(new SmtpDeliveryException(SmtpDeliveryStage.Send)));

        var result = await controller.Forgot(new ForgotPasswordRequest { Email = "CALLER@EXAMPLE.COM" });
        var unknown = await controller.Forgot(new ForgotPasswordRequest { Email = "unknown@example.com" });

        result.Should().BeOfType<Ok>();
        unknown.Should().BeOfType<Ok>();
        ScopeContext.Log.HasWarning.Should().Be(deliveryFails);
        await emailSender.Received(1).SendPasswordResetCodeAsync(user, "stored@example.com", Arg.Any<string>());
        await emailSender.DidNotReceive().SendPasswordResetCodeAsync(user, "CALLER@EXAMPLE.COM", Arg.Any<string>());
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("")]
    public async Task Forgot_Should_Return_Ok_When_Confirmed_User_Has_No_Stored_Email(
        DrnTestContextUnit services, string? storedEmail)
    {
        using var userManager = CreateUserManager();
        var emailSender = Substitute.For<IEmailSender<SampleUser>>();
        services.ServiceCollection.AddSingleton(userManager);
        services.ServiceCollection.AddSingleton(emailSender);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1" };
        userManager.FindByEmailAsync("caller@example.com").Returns(user);
        userManager.IsEmailConfirmedAsync(user).Returns(true);
        userManager.GetEmailAsync(user).Returns(storedEmail);

        var controller = new SampleIdentityPasswordController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Forgot(new ForgotPasswordRequest { Email = "caller@example.com" });

        result.Should().BeOfType<Ok>();
        ScopeContext.Log.HasWarning.Should().BeTrue();
        await emailSender.DidNotReceiveWithAnyArgs().SendPasswordResetCodeAsync(default!, default!, default!);
    }

    [Theory]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(false, true)]
    public async Task Login_Should_Only_Remember_Client_When_Mfa_Is_Not_Enforced(
        DrnTestContextUnit services, bool mfaEnforced, bool expectedRememberClient)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var authOptions = new AuthorizationOptions
        {
            DefaultPolicy = mfaEnforced
                ? new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
                : new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()
        };
        var bearerMonitor = Substitute.For<IOptionsMonitor<BearerTokenOptions>>();
        bearerMonitor.Get(Arg.Any<string>()).Returns(new BearerTokenOptions());

        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(TimeProvider.System);
        services.ServiceCollection.AddSingleton(bearerMonitor);
        services.ServiceCollection.AddSingleton(Options.Create(authOptions));
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
        if (mfaEnforced)
        {
            userManager.FindByEmailAsync("user@example.com").Returns(user);
            userManager.GetTwoFactorEnabledAsync(user).Returns(true);
            signInManager.PasswordSignInAsync(user, "Password!1", true, true).Returns(IdentitySignInResult.TwoFactorRequired);
        }
        else
        {
            signInManager.PasswordSignInAsync("user@example.com", "Password!1", true, true).Returns(IdentitySignInResult.TwoFactorRequired);
        }

        signInManager.TwoFactorAuthenticatorSignInAsync("123456", true, Arg.Any<bool>())
            .Returns(IdentitySignInResult.Success);

        var controller = new SampleIdentityLoginController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Login(new LoginRequest
        {
            Email = "user@example.com",
            Password = "Password!1",
            TwoFactorCode = "123456"
        }, useCookies: true, useSessionCookies: false);

        result.Should().BeOfType<EmptyHttpResult>();
        await signInManager.Received(1).TwoFactorAuthenticatorSignInAsync("123456", true, expectedRememberClient);
    }

    [Theory]
    [DataInlineUnit]
    public async Task Refresh_Should_Challenge_When_The_Account_Can_No_Longer_Sign_In(DrnTestContextUnit services)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var protector = new TicketDataFormat(new EphemeralDataProtectionProvider().CreateProtector("refresh-test"));
        var bearerMonitor = Substitute.For<IOptionsMonitor<BearerTokenOptions>>();
        bearerMonitor.Get(Arg.Any<string>()).Returns(new BearerTokenOptions { RefreshTokenProtector = protector });
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(TimeProvider.System);
        services.ServiceCollection.AddSingleton(bearerMonitor);
        services.ServiceCollection.AddSingleton(Options.Create(new AuthorizationOptions()));
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1" };
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id)], IdentityConstants.BearerScheme));
        signInManager.ValidateSecurityStampAsync(Arg.Any<ClaimsPrincipal?>()).Returns(user);
        signInManager.CanSignInAsync(user).Returns(false);
        var refreshToken = protector.Protect(new AuthenticationTicket(principal,
            new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) }, $"{IdentityConstants.BearerScheme}:RefreshToken"));
        var controller = new SampleIdentityLoginController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Refresh(new RefreshRequest { RefreshToken = refreshToken });

        result.Should().BeOfType<ChallengeHttpResult>();
        await signInManager.Received(1).CanSignInAsync(user);
        await signInManager.DidNotReceive().CreateUserPrincipalAsync(Arg.Any<SampleUser>());
    }

    private static void AssertValidationProblem400Metadata(Type controllerType, string methodName)
    {
        var method = controllerType.GetMethod(methodName);
        method.Should().NotBeNull();
        method!.GetCustomAttributes<ProducesResponseTypeAttribute>().Should().Contain(attr =>
            attr.StatusCode == StatusCodes.Status400BadRequest && attr.Type == typeof(ValidationProblemDetails));
    }

    private static UserManager<SampleUser> CreateUserManager() => Substitute.For<UserManager<SampleUser>>(
        Substitute.For<IUserStore<SampleUser>>(), Options.Create(new IdentityOptions()), new PasswordHasher<SampleUser>(),
        Array.Empty<IUserValidator<SampleUser>>(), Array.Empty<IPasswordValidator<SampleUser>>(),
        new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(), Substitute.For<IServiceProvider>(),
        NullLogger<UserManager<SampleUser>>.Instance);

    private static SignInManager<SampleUser> CreateSignInManager(UserManager<SampleUser> users) => Substitute.For<SignInManager<SampleUser>>(
        users, Substitute.For<IHttpContextAccessor>(), Substitute.For<IUserClaimsPrincipalFactory<SampleUser>>(),
        Options.Create(new IdentityOptions()), NullLogger<SignInManager<SampleUser>>.Instance,
        Substitute.For<IAuthenticationSchemeProvider>(), Substitute.For<IUserConfirmation<SampleUser>>());
}
