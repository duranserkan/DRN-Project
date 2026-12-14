using System.Text;
using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Scope;
using static DRN.Test.Unit.Tests.Framework.Hosting.Identity.IdentityUnitTestSupport;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sample.Hosted.Controllers.User;
using Sample.Hosted.Identity;
using Sample.Hosted.Settings;
using Sample.Domain.SampleIdentity.Users;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using IdentitySignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public partial class IdentityControllersUnitTests
{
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
        userManager.SupportsUserEmail.Returns(true);
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        if (mfaEnforced)
        {
            userManager.GetTwoFactorEnabledAsync(user).Returns(true);
            userManager.GetValidTwoFactorProvidersAsync(user).Returns(["Authenticator"]);
        }
        signInManager.PasswordSignInAsync(user, "Password!1", true, true).Returns(IdentitySignInResult.TwoFactorRequired);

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
    [DataInlineUnit(false, false)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(true, true)]
    public async Task Refresh_Should_Challenge_When_The_Account_Or_Original_Ticket_Is_Ineligible(
        DrnTestContextUnit services, bool canSignIn, bool rejectingValidatorFirst)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var protector = new TicketDataFormat(new EphemeralDataProtectionProvider().CreateProtector("refresh-test"));
        var bearerMonitor = Substitute.For<IOptionsMonitor<BearerTokenOptions>>();
        bearerMonitor.Get(Arg.Any<string>()).Returns(new BearerTokenOptions { RefreshTokenProtector = protector });
        var validator = Substitute.For<IConfirmedEmailTicketValidator<SampleUser>>();
        var accepting = Substitute.For<IConfirmedEmailTicketValidator<SampleUser>>();
        accepting.IsCurrentAsync(Arg.Any<SampleUser>(), Arg.Any<ClaimsPrincipal>()).Returns(true);
        services.ServiceCollection.AddSingleton<IConfirmedEmailTicketValidator<SampleUser>>(new IdentitySessionValidator<SampleUser>(signInManager));
        services.ServiceCollection.AddSingleton(rejectingValidatorFirst ? validator : accepting);
        services.ServiceCollection.AddSingleton(rejectingValidatorFirst ? accepting : validator);
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(TimeProvider.System);
        services.ServiceCollection.AddSingleton(bearerMonitor);
        services.ServiceCollection.AddSingleton(Options.Create(new AuthorizationOptions()));
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1" };
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id)], IdentityConstants.BearerScheme));
        signInManager.ValidateSecurityStampAsync(Arg.Any<ClaimsPrincipal?>()).Returns(user);
        signInManager.CanSignInAsync(user).Returns(canSignIn);
        userManager.SupportsUserLockout.Returns(true);
        userManager.IsLockedOutAsync(user).Returns(false);
        validator.IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>()).Returns(false);
        var refreshToken = protector.Protect(new AuthenticationTicket(principal,
            new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) }, $"{IdentityConstants.BearerScheme}:RefreshToken"));
        var controller = new SampleIdentityLoginController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Refresh(new RefreshRequest { RefreshToken = refreshToken });

        result.Should().BeOfType<ChallengeHttpResult>();
        await signInManager.Received(1).CanSignInAsync(user);
        await userManager.Received(canSignIn ? 1 : 0).IsLockedOutAsync(user);
        await validator.Received(canSignIn ? 1 : 0).IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>());
        await accepting.Received(canSignIn && !rejectingValidatorFirst ? 1 : 0).IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>());
        await signInManager.DidNotReceive().CreateUserPrincipalAsync(Arg.Any<SampleUser>());
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Optional_Mfa_Login_Should_Use_Only_The_Identifier_Supported_By_The_Store(
        DrnTestContextUnit services, bool supportsEmail)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var bearerMonitor = Substitute.For<IOptionsMonitor<BearerTokenOptions>>();
        bearerMonitor.Get(Arg.Any<string>()).Returns(new BearerTokenOptions());
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(TimeProvider.System);
        services.ServiceCollection.AddSingleton(bearerMonitor);
        services.ServiceCollection.AddSingleton(Options.Create(new AuthorizationOptions()));
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        ScopeContext.InitializeForTest(services);

        var identifier = supportsEmail ? "alice@example.com" : "alice";
        var user = new SampleUser { UserName = identifier };
        userManager.SupportsUserEmail.Returns(supportsEmail);
        userManager.FindByEmailAsync(identifier).Returns((SampleUser?)null);
        userManager.FindByNameAsync(identifier).Returns(user);
        signInManager.PasswordSignInAsync(user, "Password!1", false, true).Returns(IdentitySignInResult.Success);

        var controller = new SampleIdentityLoginController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Login(new LoginRequest { Email = identifier, Password = "Password!1" },
            useCookies: false, useSessionCookies: false);

        if (supportsEmail)
            result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        else
            result.Should().BeOfType<EmptyHttpResult>();
        await userManager.Received(supportsEmail ? 1 : 0).FindByEmailAsync(identifier);
        await userManager.Received(supportsEmail ? 0 : 1).FindByNameAsync(identifier);
        await signInManager.Received(supportsEmail ? 0 : 1).PasswordSignInAsync(user, "Password!1", false, true);
    }

    [Theory]
    [DataInlineUnit("missing")]
    [DataInlineUnit("oversized")]
    [DataInlineUnit("failed-authenticator")]
    [DataInlineUnit("locked-out-recovery")]
    public async Task Inline_Login_Should_Leave_Browser_Challenge_Cookies_Untouched_On_Failure(
        DrnTestContextUnit services, string scenario)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var authService = Substitute.For<IAuthenticationService>();
        var bearerMonitor = Substitute.For<IOptionsMonitor<BearerTokenOptions>>();
        bearerMonitor.Get(Arg.Any<string>()).Returns(new BearerTokenOptions());
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(authService);
        services.ServiceCollection.AddSingleton(TimeProvider.System);
        services.ServiceCollection.AddSingleton(bearerMonitor);
        services.ServiceCollection.AddSingleton(Options.Create(new AuthorizationOptions()));
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
        userManager.SupportsUserEmail.Returns(true);
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        userManager.GetUserIdAsync(user).Returns(user.Id);
        signInManager.PasswordSignInAsync(user, "Password!1", false, true).Returns(IdentitySignInResult.TwoFactorRequired);
        signInManager.TwoFactorAuthenticatorSignInAsync("000000", false, false).Returns(IdentitySignInResult.Failed);
        signInManager.TwoFactorRecoveryCodeSignInAsync("BAD-CODE").Returns(IdentitySignInResult.LockedOut);

        var http = new DefaultHttpContext { RequestServices = services };
        var controller = new SampleIdentityLoginController { ControllerContext = new ControllerContext { HttpContext = http } };
        var request = scenario switch
        {
            "missing" => new LoginRequest { Email = "user@example.com", Password = "Password!1" },
            "oversized" => new LoginRequest { Email = "user@example.com", Password = "Password!1", TwoFactorRecoveryCode = new string('R', 65) },
            "failed-authenticator" => new LoginRequest { Email = "user@example.com", Password = "Password!1", TwoFactorCode = "000000" },
            _ => new LoginRequest { Email = "user@example.com", Password = "Password!1", TwoFactorRecoveryCode = "BAD-CODE" }
        };

        var result = await controller.Login(request, useCookies: false, useSessionCookies: false);

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        await authService.DidNotReceive().SignOutAsync(http, IdentityConstants.TwoFactorUserIdScheme, null);
        await authService.DidNotReceive().SignInAsync(http, IdentityConstants.TwoFactorUserIdScheme,
            Arg.Any<ClaimsPrincipal>(), Arg.Any<AuthenticationProperties?>());
    }

    [Theory]
    [DataInlineUnit(65, true)]
    [DataInlineUnit(64, false)]
    public async Task Login_Should_Reject_Oversized_TwoFactorRecoveryCode_Before_Redemption(
        DrnTestContextUnit services, int codeLength, bool rejectedBeforeRedemption)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var authOptions = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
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
        userManager.SupportsUserEmail.Returns(true);
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        userManager.GetUserIdAsync(user).Returns(user.Id);
        userManager.GetTwoFactorEnabledAsync(user).Returns(true);
        userManager.GetValidTwoFactorProvidersAsync(user).Returns(["Authenticator"]);
        signInManager.PasswordSignInAsync(user, "Password!1", true, true).Returns(IdentitySignInResult.TwoFactorRequired);
        signInManager.TwoFactorRecoveryCodeSignInAsync(Arg.Any<string>()).Returns(IdentitySignInResult.Success);

        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var http = new DefaultHttpContext { RequestServices = services };
        http.Features.Set<IScopedLog>(log);
        var controller = new SampleIdentityLoginController { ControllerContext = new ControllerContext { HttpContext = http } };

        var recoveryCode = new string('A', codeLength);
        var result = await controller.Login(new LoginRequest
        {
            Email = "user@example.com",
            Password = "Password!1",
            TwoFactorRecoveryCode = recoveryCode
        }, useCookies: true, useSessionCookies: false);

        if (rejectedBeforeRedemption)
        {
            result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
            await signInManager.DidNotReceiveWithAnyArgs().TwoFactorRecoveryCodeSignInAsync(default!);
            log.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
            log.EventOutcome.Should().Be("failed");
            log.EventReason.Should().Be("invalid_credentials");
            var logs = log.GetLogs();
            logs["IdentitySignInFailureStage"].Should().Be("RecoveryCode");
            logs["IdentityAuditUserId"].Should().Be(user.Id);
        }
        else
        {
            result.Should().BeOfType<EmptyHttpResult>();
            await signInManager.Received(1).TwoFactorRecoveryCodeSignInAsync(recoveryCode);
        }
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Login_With_NonDrn_SignInManager_Under_Enforced_Mfa_Should_Block_Bypass(
        DrnTestContextUnit services, bool rememberedClient)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var authOptions = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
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
        userManager.SupportsUserEmail.Returns(true);
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        userManager.GetTwoFactorEnabledAsync(user).Returns(true);
        userManager.GetValidTwoFactorProvidersAsync(user).Returns(rememberedClient ? ["Authenticator"] : []);
        signInManager.IsTwoFactorClientRememberedAsync(user).Returns(rememberedClient);

        var controller = new SampleIdentityLoginController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Login(new LoginRequest { Email = "user@example.com", Password = "Password!1" },
            useCookies: true, useSessionCookies: false);

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        await signInManager.Received(rememberedClient ? 1 : 0).ForgetTwoFactorClientAsync();
        await signInManager.DidNotReceiveWithAnyArgs().PasswordSignInAsync(default(SampleUser)!, default!, default, default);
    }

    [Theory]
    [DataInlineUnit(true, true)]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(false, false)]
    public async Task Login_Under_Enforced_Mfa_When_PasswordSignIn_Bypasses_TwoFactor_Should_Never_Issue_Or_SignOut_Bearer(
        DrnTestContextUnit services, bool useCookies, bool applicationSchemeRegistered)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var authService = Substitute.For<IAuthenticationService>();
        var schemes = Substitute.For<IAuthenticationSchemeProvider>();
        schemes.GetSchemeAsync(IdentityConstants.ApplicationScheme).Returns(applicationSchemeRegistered
            ? new AuthenticationScheme(IdentityConstants.ApplicationScheme, null, typeof(StubAuthHandler))
            : (AuthenticationScheme?)null);
        var authOptions = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
        };
        var bearerMonitor = Substitute.For<IOptionsMonitor<BearerTokenOptions>>();
        bearerMonitor.Get(Arg.Any<string>()).Returns(new BearerTokenOptions());
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(authService);
        services.ServiceCollection.AddSingleton(schemes);
        services.ServiceCollection.AddSingleton(TimeProvider.System);
        services.ServiceCollection.AddSingleton(bearerMonitor);
        services.ServiceCollection.AddSingleton(Options.Create(authOptions));
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
        userManager.SupportsUserEmail.Returns(true);
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        userManager.GetUserIdAsync(user).Returns(user.Id);
        userManager.GetTwoFactorEnabledAsync(user).Returns(true);
        userManager.GetValidTwoFactorProvidersAsync(user).Returns(["Authenticator"]);
        signInManager.IsTwoFactorClientRememberedAsync(user).Returns(false);

        string? schemeDuringPasswordSignIn = null;
        signInManager.PasswordSignInAsync(user, "Password!1", Arg.Any<bool>(), true).Returns(_ =>
        {
            schemeDuringPasswordSignIn = signInManager.AuthenticationScheme;
            return IdentitySignInResult.Success;
        });

        var http = new DefaultHttpContext { RequestServices = services };
        var controller = new SampleIdentityLoginController { ControllerContext = new ControllerContext { HttpContext = http } };

        var result = await controller.Login(new LoginRequest { Email = "user@example.com", Password = "Password!1" },
            useCookies: useCookies, useSessionCookies: false);

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        schemeDuringPasswordSignIn.Should().Be(IdentityConstants.ApplicationScheme);
        await authService.DidNotReceive().SignOutAsync(http, IdentityConstants.BearerScheme, Arg.Any<AuthenticationProperties?>());
        await authService.Received(applicationSchemeRegistered ? 1 : 0)
            .SignOutAsync(http, IdentityConstants.ApplicationScheme, null);
    }

    [Theory]
    [DataInlineUnit]
    public async Task Login_Bearer_Under_Enforced_Mfa_Should_Select_Bearer_Scheme_Only_After_TwoFactor_Challenge(DrnTestContextUnit services)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var authOptions = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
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
        userManager.SupportsUserEmail.Returns(true);
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        userManager.GetTwoFactorEnabledAsync(user).Returns(true);
        userManager.GetValidTwoFactorProvidersAsync(user).Returns(["Authenticator"]);
        signInManager.IsTwoFactorClientRememberedAsync(user).Returns(false);

        string? schemeDuringPasswordSignIn = null;
        string? schemeDuringTwoFactorSignIn = null;
        signInManager.PasswordSignInAsync(user, "Password!1", false, true).Returns(_ =>
        {
            schemeDuringPasswordSignIn = signInManager.AuthenticationScheme;
            return IdentitySignInResult.TwoFactorRequired;
        });
        signInManager.TwoFactorAuthenticatorSignInAsync("123456", false, false).Returns(_ =>
        {
            schemeDuringTwoFactorSignIn = signInManager.AuthenticationScheme;
            return IdentitySignInResult.Success;
        });

        var controller = new SampleIdentityLoginController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Login(new LoginRequest
        {
            Email = "user@example.com",
            Password = "Password!1",
            TwoFactorCode = "123456"
        }, useCookies: false, useSessionCookies: false);

        result.Should().BeOfType<EmptyHttpResult>();
        schemeDuringPasswordSignIn.Should().Be(IdentityConstants.ApplicationScheme);
        schemeDuringTwoFactorSignIn.Should().Be(IdentityConstants.BearerScheme);
    }

    [Theory]
    [DataInlineUnit("unknown-account", 1)]
    [DataInlineUnit("not-allowed", 1)]
    [DataInlineUnit("already-locked-out", 1)]
    [DataInlineUnit("passwordless", 1)]
    [DataInlineUnit("mfa-no-providers", 1)]
    [DataInlineUnit("mfa-remembered", 1)]
    [DataInlineUnit("wrong-password-with-hash", 0)]
    public async Task Login_Should_Run_Dummy_Hash_On_NonDrn_Skipped_Password_Paths(
        DrnTestContextUnit services, string scenario, int expectedDummyHashes)
    {
        var hasher = Substitute.For<IPasswordHasher<SampleUser>>();
        hasher.HashPassword(Arg.Any<SampleUser>(), Arg.Any<string>()).Returns("dummy-hash");
        var store = Substitute.For<IUserPasswordStore<SampleUser>, IUserLockoutStore<SampleUser>, IUserEmailStore<SampleUser>>();
        using var userManager = CreateUserManagerWithStore(store);
        var signInManager = CreateSignInManager(userManager);
        var mfaEnforced = scenario is "mfa-no-providers" or "mfa-remembered";
        var authOptions = new AuthorizationOptions
        {
            DefaultPolicy = mfaEnforced
                ? new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
                : new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()
        };
        var bearerMonitor = Substitute.For<IOptionsMonitor<BearerTokenOptions>>();
        bearerMonitor.Get(Arg.Any<string>()).Returns(new BearerTokenOptions());
        services.ServiceCollection.AddSingleton(hasher);
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(TimeProvider.System);
        services.ServiceCollection.AddSingleton(bearerMonitor);
        services.ServiceCollection.AddSingleton(Options.Create(authOptions));
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
        userManager.SupportsUserEmail.Returns(true);
        userManager.SupportsUserLockout.Returns(true);
        userManager.SupportsUserPassword.Returns(true);
        userManager.FindByEmailAsync("user@example.com").Returns(scenario == "unknown-account" ? null : user);
        userManager.IsLockedOutAsync(user).Returns(scenario == "already-locked-out");
        userManager.HasPasswordAsync(user).Returns(scenario != "passwordless");
        userManager.GetTwoFactorEnabledAsync(user).Returns(true);
        userManager.GetValidTwoFactorProvidersAsync(user).Returns(scenario == "mfa-no-providers" ? [] : ["Authenticator"]);
        signInManager.IsTwoFactorClientRememberedAsync(user).Returns(scenario == "mfa-remembered");
        signInManager.PasswordSignInAsync(user, "Password!1", false, true).Returns(scenario switch
        {
            "not-allowed" => IdentitySignInResult.NotAllowed,
            "already-locked-out" => IdentitySignInResult.LockedOut,
            _ => IdentitySignInResult.Failed
        });

        var controller = new SampleIdentityLoginController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Login(new LoginRequest { Email = "user@example.com", Password = "Password!1" },
            useCookies: false, useSessionCookies: false);

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        hasher.Received(expectedDummyHashes).HashPassword(Arg.Any<SampleUser>(), Arg.Any<string>());
    }

    private sealed class StubAuthHandler : IAuthenticationHandler
    {
        public Task InitializeAsync(AuthenticationScheme scheme, HttpContext context) => Task.CompletedTask;
        public Task<AuthenticateResult> AuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
        public Task ChallengeAsync(AuthenticationProperties? properties) => Task.CompletedTask;
        public Task ForbidAsync(AuthenticationProperties? properties) => Task.CompletedTask;
    }
}
