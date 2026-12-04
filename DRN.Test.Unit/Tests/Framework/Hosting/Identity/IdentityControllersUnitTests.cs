using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authorization;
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
    public void Password_And_Register_Controllers_Should_Declare_ApiController_AllowAnonymous_And_ValidationProblem_Metadata()
    {
        typeof(IdentityPasswordControllerBase<>).GetCustomAttribute<ApiControllerAttribute>().Should().NotBeNull();
        typeof(IdentityPasswordControllerBase<>).GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull();

        AssertValidationProblem400Metadata(typeof(IdentityPasswordControllerBase<>), nameof(IdentityPasswordControllerBase<SampleUser>.Reset));
        AssertValidationProblem400Metadata(typeof(IdentityPasswordControllerBase<>), nameof(IdentityPasswordControllerBase<SampleUser>.Forgot));
        AssertValidationProblem400Metadata(typeof(IdentityRegisterControllerBase<>), nameof(IdentityRegisterControllerBase<SampleUser>.ResendConfirmationEmail));
    }

    [Theory]
    [DataInlineUnit]
    public async Task ResendConfirmationEmail_Should_Send_To_Stored_Email_Instead_Of_Caller_Input(DrnTestContextUnit services)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var userStore = Substitute.For<IUserStore<SampleUser>>();
        var confirmationService = Substitute.For<IIdentityConfirmationService>();
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(userStore);
        services.ServiceCollection.AddSingleton(confirmationService);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "stored@example.com" };
        userManager.FindByEmailAsync("CALLER@EXAMPLE.COM").Returns(user);
        userManager.GetEmailAsync(user).Returns("stored@example.com");

        var httpContext = new DefaultHttpContext { RequestServices = services };
        var controller = new SampleIdentityRegisterController
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };

        var result = await controller.ResendConfirmationEmail(new ResendConfirmationEmailRequest { Email = "CALLER@EXAMPLE.COM" });

        result.Should().BeOfType<Ok>();
        await confirmationService.Received(1).SendConfirmationEmailAsync(
            user, userManager, httpContext, controller.EmailEndpoint, "stored@example.com", false);
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("")]
    public async Task ResendConfirmationEmail_Should_Return_MissingEmail_When_Stored_Email_Is_Empty(
        DrnTestContextUnit services, string? storedEmail)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var userStore = Substitute.For<IUserStore<SampleUser>>();
        var confirmationService = Substitute.For<IIdentityConfirmationService>();
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(userStore);
        services.ServiceCollection.AddSingleton(confirmationService);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1" };
        userManager.FindByEmailAsync("caller@example.com").Returns(user);
        userManager.GetEmailAsync(user).Returns(storedEmail);

        var controller = new SampleIdentityRegisterController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.ResendConfirmationEmail(new ResendConfirmationEmailRequest { Email = "caller@example.com" });

        var problem = result.Should().BeOfType<ValidationProblem>().Which;
        problem.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        problem.ProblemDetails.Errors.Should().ContainKey("MissingEmail")
            .WhoseValue.Should().Equal("Users must have an email.");
        await confirmationService.DidNotReceiveWithAnyArgs().SendConfirmationEmailAsync<SampleUser>(
            default!, default!, default!, default!, default!, default);
    }

    [Theory]
    [DataInlineUnit]
    public async Task Forgot_Should_Send_Reset_Code_To_Stored_Email_Instead_Of_Caller_Input(DrnTestContextUnit services)
    {
        using var userManager = CreateUserManager();
        var emailSender = Substitute.For<IEmailSender<SampleUser>>();
        services.ServiceCollection.AddSingleton(userManager);
        services.ServiceCollection.AddSingleton(emailSender);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "stored@example.com" };
        userManager.FindByEmailAsync("CALLER@EXAMPLE.COM").Returns(user);
        userManager.IsEmailConfirmedAsync(user).Returns(true);
        userManager.GetEmailAsync(user).Returns("stored@example.com");
        userManager.GeneratePasswordResetTokenAsync(user).Returns("reset-token");

        var controller = new SampleIdentityPasswordController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Forgot(new ForgotPasswordRequest { Email = "CALLER@EXAMPLE.COM" });

        result.Should().BeOfType<Ok>();
        await emailSender.Received(1).SendPasswordResetCodeAsync(user, "stored@example.com", Arg.Any<string>());
        await emailSender.DidNotReceive().SendPasswordResetCodeAsync(user, "CALLER@EXAMPLE.COM", Arg.Any<string>());
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("")]
    public async Task Forgot_Should_Return_MissingEmail_When_Confirmed_User_Has_No_Stored_Email(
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

        var problem = result.Should().BeOfType<ValidationProblem>().Which;
        problem.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        problem.ProblemDetails.Errors.Should().ContainKey("MissingEmail")
            .WhoseValue.Should().Equal("Users must have an email.");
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
