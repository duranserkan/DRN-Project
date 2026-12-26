using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using static DRN.Test.Unit.Tests.Framework.Hosting.Identity.IdentityUnitTestSupport;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public partial class IdentityControllersUnitTests
{
    [Theory]
    [DataInlineUnit("12345")]
    [DataInlineUnit("12x456")]
    [DataInlineUnit("１２３４５６")]
    [DataInlineUnit("1234567")]
    [DataInlineUnit("12-34-56")]
    public async Task Malformed_Authenticator_Code_Should_Count_Once_Without_Reading_Secrets(string code)
    {
        using var users = CreateUserManager();
        var store = ConfigureFactorAttempts(users);
        var user = new IdentityUser();
        store.ExecuteAttemptAsync(user, Arg.Any<Func<Task<bool>>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<Func<Task<bool>>>()());
        var provider = new DrnAuthenticatorTokenProvider<IdentityUser>(store, TimeProvider.System);

        (await provider.ValidateAsync("TwoFactor", code, users, user)).Should().BeFalse();

        await users.Received(1).AccessFailedAsync(user);
        await users.DidNotReceive().GetAuthenticatorKeyAsync(user);
        await users.DidNotReceive().GetAuthenticationTokenAsync(user, Arg.Any<string>(), Arg.Any<string>());
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Factor_Changes_Should_Require_An_Idle_Shared_Store_Before_Verification(DrnTestContextUnit services, bool differentStore)
    {
        using var users = CreateUserManager();
        var (controller, user, _) = CreateMfaController(services, users);
        var store = (IIdentityAttemptStore<IdentityUser>)services.GetRequiredService<IUserStore<IdentityUser>>();
        if (differentStore)
        {
            var other = Substitute.For<IIdentityAttemptStore<IdentityUser>>();
            users.ServiceProvider.GetService(typeof(IUserStore<IdentityUser>)).Returns(other);
        }
        else
            store.IsAttemptActive.Returns(true);
        users.GetTwoFactorEnabledAsync(user).Returns(true);
        var result = await controller.TwoFactorAuth(new TwoFactorRequest { ResetRecoveryCodes = true, TwoFactorCode = "123456" });

        result.Should().BeOfType<StatusCodeHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        await users.DidNotReceive().VerifyTwoFactorTokenAsync(user, Arg.Any<string>(), Arg.Any<string>());
        await users.DidNotReceive().AccessFailedAsync(user);
        await users.DidNotReceive().GenerateNewTwoFactorRecoveryCodesAsync(user, Arg.Any<int>());
    }

    [Theory]
    [DataInlineUnit]
    public async Task Ineligible_Account_Should_Reject_Enrollment_Before_Verification(DrnTestContextUnit services)
    {
        using var users = CreateUserManager();
        var (controller, user, manager) = CreateMfaController(services, users);
        manager.CanSignInAsync(user).Returns(false);
        users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, "123456").Returns(true);

        var result = await controller.TwoFactorAuth(new TwoFactorRequest { Enable = true, TwoFactorCode = "123456" });

        result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey("InvalidTwoFactorCode");
        await manager.Received(1).CanSignInAsync(user);
        await users.DidNotReceive().VerifyTwoFactorTokenAsync(user, Arg.Any<string>(), Arg.Any<string>());
        await users.DidNotReceive().AccessFailedAsync(user);
        await users.DidNotReceive().ResetAccessFailedCountAsync(user);
        await users.DidNotReceive().SetTwoFactorEnabledAsync(user, Arg.Any<bool>());
        await users.DidNotReceive().GenerateNewTwoFactorRecoveryCodesAsync(user, Arg.Any<int>());
    }

    [Theory]
    [DataInlineUnit("disable", null, 0)]
    [DataInlineUnit("reset", null, 0)]
    [DataInlineUnit("codes", null, 0)]
    [DataInlineUnit("disable", "invalid", 1)]
    [DataInlineUnit("reset", "012345", 1)]
    [DataInlineUnit("codes", "012345", 1)]
    public async Task Enrolled_Mutations_Should_Reject_Missing_Or_Failed_Proof_Before_Any_Factor_Write(
        DrnTestContextUnit services, string operation, string? proof, int attempts)
    {
        var store = Substitute.For<IStagedIdentityStore<IdentityUser>, IIdentityAttemptStore<IdentityUser>>();
        using var users = IdentityManagerSubstitutes.CreateUserManager(store);
        var (controller, user, _) = CreateMfaController(services, users);
        users.GetTwoFactorEnabledAsync(user).Returns(true);
        var request = new TwoFactorRequest
        {
            Enable = operation == "disable" ? false : null,
            ResetSharedKey = operation == "reset", ResetRecoveryCodes = operation == "codes", TwoFactorCode = proof
        };

        var result = await controller.TwoFactorAuth(request);
        result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors
            .Should().ContainKey(proof == null ? "RequiresTwoFactor" : "InvalidTwoFactorCode");
        await users.Received(attempts).VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, Arg.Any<string>());
        await users.Received(attempts).AccessFailedAsync(user);
        await users.DidNotReceive().ResetAccessFailedCountAsync(user);
        await users.DidNotReceive().SetTwoFactorEnabledAsync(user, Arg.Any<bool>());
        await users.DidNotReceive().GenerateNewTwoFactorRecoveryCodesAsync(user, Arg.Any<int>());
        await store.DidNotReceiveWithAnyArgs().SetAuthenticatorKeyAsync(default!, default!, default);
        await store.DidNotReceiveWithAnyArgs().ReplaceCodesAsync(default!, default!, default);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task TwoFactorAuth_Should_Disable_Clear_Codes_And_Reset_Key_Through_UserManager(
        DrnTestContextUnit services, bool resetSharedKey)
    {
        var store = Substitute.For<IStagedIdentityStore<IdentityUser>, IIdentityAttemptStore<IdentityUser>>();
        using var users = IdentityManagerSubstitutes.CreateUserManager(store);
        var (controller, user, signInManager) = CreateMfaController(services, users);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        controller.HttpContext.Features.Set<IScopedLog>(log);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.GetTwoFactorEnabledAsync(user).Returns(true, false);
        users.SetTwoFactorEnabledAsync(user, false).Returns(IdentityResult.Success);
        users.SupportsUserTwoFactorRecoveryCodes.Returns(true);
        users.GenerateNewAuthenticatorKey().Returns("NEWKEY123456");
        users.GetAuthenticatorKeyAsync(user).Returns("NEWKEY123456");

        users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, "123456").Returns(true);
        var request = resetSharedKey ? new TwoFactorRequest { ResetSharedKey = true, TwoFactorCode = "123456" }
            : new TwoFactorRequest { Enable = false, TwoFactorCode = "123456" };
        var result = await controller.TwoFactorAuth(request);

        var response = result.Should().BeOfType<Ok<TwoFactorResponse>>().Which.Value!;
        response.IsTwoFactorEnabled.Should().BeFalse();
        response.SharedKey.Should().Be("NEWKEY123456");
        response.RecoveryCodesLeft.Should().Be(0);
        Received.InOrder(() =>
        {
            _ = store.SetAuthenticatorKeyAsync(user, "NEWKEY123456", Arg.Any<CancellationToken>());
            _ = store.ReplaceCodesAsync(user, Arg.Is<IEnumerable<string>>(codes => !codes.Any()), Arg.Any<CancellationToken>());
            _ = users.SetTwoFactorEnabledAsync(user, false);
        });
        log.EventId.Should().Be(HostingLogEvents.IdentityFactorChanged.Id);
        log.EventOutcome.Should().Be(resetSharedKey ? "reset" : "disabled");
        log.EventReason.Should().Be(resetSharedKey ? "shared_key_reset" : "authenticator_disabled");
        await signInManager.DidNotReceive().SignOutAsync();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task TwoFactorAuth_Should_Reject_Conflicting_Requests_And_Unsupported_Stores_Before_Writing(
        DrnTestContextUnit services, bool rejectRecoveryReset)
    {
        using var users = CreateUserManager();
        var (controller, user, signInManager) = CreateMfaController(services, users);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        controller.HttpContext.Features.Set<IScopedLog>(log);
        users.GetTwoFactorEnabledAsync(user).Returns(true);
        users.SupportsUserTwoFactorRecoveryCodes.Returns(true);

        users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, "123456").Returns(true);
        var result = await controller.TwoFactorAuth(new TwoFactorRequest
        {
            Enable = false, ResetRecoveryCodes = rejectRecoveryReset, TwoFactorCode = "123456"
        });

        var problem = result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails;
        problem.Errors.Should().ContainKey(rejectRecoveryReset ? "RequiresEnrollment" : "AtomicRemovalUnavailable");
        await users.DidNotReceive().SetTwoFactorEnabledAsync(Arg.Any<IdentityUser>(), Arg.Any<bool>());
        await users.DidNotReceive().GenerateNewTwoFactorRecoveryCodesAsync(Arg.Any<IdentityUser>(), Arg.Any<int>());
        await users.DidNotReceive().ResetAuthenticatorKeyAsync(user);
        await users.DidNotReceive().GetAuthenticatorKeyAsync(user);
        await signInManager.DidNotReceive().SignOutAsync();
        if (rejectRecoveryReset)
            log.Event.Should().BeNull();
        else
            log.Event.Should().Be(new ScopeEvent(HostingLogEvents.IdentityFactorChanged, "failed", "authenticator_removal_write_failed"));
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task TwoFactorAuth_Disable_Should_Stage_Store_Mutations_Atomically_When_Store_Is_Registered_And_Fail_Closed_Otherwise(
        DrnTestContextUnit services, bool hasStoreInDi)
    {
        var store = hasStoreInDi
            ? Substitute.For<IIdentityAttemptStore<IdentityUser>, IStagedIdentityStore<IdentityUser>>()
            : Substitute.For<IIdentityAttemptStore<IdentityUser>, IUserAuthenticatorKeyStore<IdentityUser>, IUserTwoFactorRecoveryCodeStore<IdentityUser>>();
        using var users = IdentityManagerSubstitutes.CreateUserManager(store);
        if (hasStoreInDi)
        {
            var staged = (IStagedIdentityStore<IdentityUser>)store;
            var (controller, user, signInManager) = CreateMfaController(services, users);
            users.GetTwoFactorEnabledAsync(user).Returns(true);
            users.GenerateNewAuthenticatorKey().Returns("STAGEDKEY123");
            users.SetTwoFactorEnabledAsync(user, false).Returns(IdentityResult.Failed(new IdentityError { Code = "DisableFailed", Description = "Failed." }));

            users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, "123456").Returns(true);
            var result = await controller.TwoFactorAuth(new TwoFactorRequest { Enable = false, TwoFactorCode = "123456" });

            result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey("DisableFailed");
            Received.InOrder(() =>
            {
                _ = staged.SetAuthenticatorKeyAsync(user, "STAGEDKEY123", Arg.Any<CancellationToken>());
                _ = ((IUserTwoFactorRecoveryCodeStore<IdentityUser>)store).ReplaceCodesAsync(user, Arg.Is<IEnumerable<string>>(c => !c.Any()), Arg.Any<CancellationToken>());
                _ = users.SetTwoFactorEnabledAsync(user, false);
            });
            await users.DidNotReceive().ResetAuthenticatorKeyAsync(user);
            await signInManager.DidNotReceive().SignOutAsync();
            return;
        }

        var (fallbackController, fallbackUser, fallbackSignInManager) = CreateMfaController(services, users);
        users.GetTwoFactorEnabledAsync(fallbackUser).Returns(true);
        users.SupportsUserTwoFactorRecoveryCodes.Returns(true);

        users.VerifyTwoFactorTokenAsync(fallbackUser, users.Options.Tokens.AuthenticatorTokenProvider, "123456").Returns(true);
        var fallbackResult = await fallbackController.TwoFactorAuth(new TwoFactorRequest { Enable = false, TwoFactorCode = "123456" });

        fallbackResult.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey("AtomicRemovalUnavailable");
        await users.DidNotReceive().ResetAuthenticatorKeyAsync(fallbackUser);
        await users.DidNotReceive().GenerateNewTwoFactorRecoveryCodesAsync(fallbackUser, 0);
        await users.DidNotReceive().SetTwoFactorEnabledAsync(Arg.Any<IdentityUser>(), Arg.Any<bool>());
        await fallbackSignInManager.DidNotReceive().SignOutAsync();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Custom_Atomic_Removal_Should_Run_Only_After_Fresh_Proof_Without_A_Staged_Store(
        DrnTestContextUnit services, bool resetKey)
    {
        using var users = CreateUserManager();
        var (original, user, _) = CreateMfaController(services, users);
        var store = services.GetRequiredService<IUserStore<IdentityUser>>();
        store.Should().BeAssignableTo<IIdentityAttemptStore<IdentityUser>>();
        store.Should().NotBeAssignableTo<IStagedIdentityStore<IdentityUser>>();
        var controller = new CustomRemovalController { ControllerContext = original.ControllerContext };
        users.GetTwoFactorEnabledAsync(user).Returns(_ => !controller.Removed);
        users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, "123456").Returns(true);
        users.GetAuthenticatorKeyAsync(user).Returns("ROTATED");

        TwoFactorRequest Request(string? code) => new()
        {
            Enable = resetKey ? null : false, ResetSharedKey = resetKey, TwoFactorCode = code
        };

        (await controller.TwoFactorAuth(Request(null))).Should().BeOfType<ValidationProblem>()
            .Which.ProblemDetails.Errors.Should().ContainKey("RequiresTwoFactor");
        (await controller.TwoFactorAuth(Request("000000"))).Should().BeOfType<ValidationProblem>()
            .Which.ProblemDetails.Errors.Should().ContainKey("InvalidTwoFactorCode");
        controller.Removed.Should().BeFalse();
        var result = await controller.TwoFactorAuth(Request("123456"));
        var response = result.Should().BeOfType<Ok<TwoFactorResponse>>().Which.Value!;
        response.IsTwoFactorEnabled.Should().BeFalse();
        response.SharedKey.Should().Be("ROTATED");
        controller.Removed.Should().BeTrue();
        await users.DidNotReceive().ResetAuthenticatorKeyAsync(user);
    }

    private sealed class CustomRemovalController : ManagementProbeController
    {
        internal bool Removed { get; private set; }

        protected override Task<IdentityResult> DisableTwoFactorAsync(UserManager<IdentityUser> userManager, IdentityUser user)
        {
            Removed = true;
            return Task.FromResult(IdentityResult.Success);
        }
    }

    [Theory]
    [DataInlineUnit]
    public async Task Missing_Bearer_Scheme_Should_Not_Exempt_Custom_Hosts_From_Antiforgery(DrnTestContextUnit services)
    {
        services.ServiceCollection.AddLogging();
        services.ServiceCollection.AddAuthentication().AddCookie("CustomCookie");
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Headers.Authorization = "Bearer ignored";
        (await IdentityMfaPolicy.UsesBearerAsync(http)).Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit("u1", ClaimsIdentity.DefaultIssuer, true)]
    [DataInlineUnit("u1", "unrelated", false)]
    [DataInlineUnit("different", ClaimsIdentity.DefaultIssuer, false)]
    public async Task Bearer_Exemption_Should_Match_The_Authorized_Subject_And_Issuer(
        DrnTestContextUnit services, string subject, string issuer, bool expected)
    {
        using var users = CreateUserManager();
        var authentication = Substitute.For<IAuthenticationService>();
        services.ServiceCollection.AddSingleton(authentication);
        var (controller, _, _) = CreateMfaController(services, users);
        var http = controller.HttpContext;
        http.Request.Headers.Authorization = "Bearer valid";
        var feature = Substitute.For<IAuthenticateResultFeature>();
        feature.AuthenticateResult.Returns(AuthenticateResult.Success(new AuthenticationTicket(http.User, "Identity.BearerAndApplication")));
        http.Features.Set(feature);
        var bearer = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, subject, ClaimValueTypes.String, issuer)
        ], IdentityConstants.ApplicationScheme));
        authentication.AuthenticateAsync(http, IdentityConstants.BearerScheme).Returns(
            AuthenticateResult.Success(new AuthenticationTicket(bearer, $"{IdentityConstants.BearerScheme}:AccessToken")));

        (await IdentityMfaPolicy.UsesBearerAsync(http)).Should().Be(expected);
    }

    [Theory]
    [DataInlineUnit(true, true, true, false, true, true)]
    [DataInlineUnit(true, false, true, false, true, false)]
    [DataInlineUnit(true, true, false, false, true, false)]
    [DataInlineUnit(false, false, true, false, false, false)]
    [DataInlineUnit(true, true, true, true, false, false)]
    [DataInlineUnit(true, true, true, true, true, true)]
    public async Task TwoFactorAuth_Disable_Should_Sign_Out_Only_The_Selected_Matching_Cookie(
        DrnTestContextUnit services, bool hasCookieSession, bool matchingCookieUser, bool wasEnabled,
        bool bearerSucceededWithAppType, bool cookieSelected, bool expectedSignOut)
    {
        using var users = IdentityManagerSubstitutes.CreateUserManager(
            Substitute.For<IStagedIdentityStore<IdentityUser>, IIdentityAttemptStore<IdentityUser>>());
        var authService = Substitute.For<IAuthenticationService>();
        services.ServiceCollection.AddLogging();
        services.ServiceCollection.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.ServiceCollection.AddAuthentication()
            .AddCookie(IdentityConstants.BearerScheme)
            .AddCookie(IdentityConstants.ApplicationScheme, options =>
            {
                options.Cookie.Name = "test-application";
                options.ForwardSignOut = "External";
            });
        services.ServiceCollection.AddSingleton(authService);
        var usesApplicationIdentity = hasCookieSession || bearerSucceededWithAppType;
        var authenticationType = usesApplicationIdentity ? IdentityConstants.ApplicationScheme : IdentityConstants.BearerScheme;
        var (controller, user, signInManager) = CreateMfaController(services, users, authenticationType);
        var http = controller.HttpContext;
        if (bearerSucceededWithAppType)
        {
            http.Request.Headers.Authorization = "Bearer valid";
            var selectedScheme = cookieSelected ? IdentityConstants.ApplicationScheme : IdentityConstants.BearerScheme;
            var feature = Substitute.For<IAuthenticateResultFeature>();
            feature.AuthenticateResult.Returns(AuthenticateResult.Success(new AuthenticationTicket(http.User, selectedScheme)));
            http.Features.Set(feature);
        }
        authService.AuthenticateAsync(http, IdentityConstants.BearerScheme).Returns(bearerSucceededWithAppType
            ? AuthenticateResult.Success(new AuthenticationTicket(http.User, IdentityConstants.BearerScheme))
            : AuthenticateResult.NoResult());
        if (bearerSucceededWithAppType)
            (await IdentityMfaPolicy.UsesBearerAsync(http)).Should().Be(!cookieSelected);
        var cookieSubject = matchingCookieUser ? user.Id : "other-user";
        var cookiePrincipal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, cookieSubject)], IdentityConstants.ApplicationScheme));
        authService.AuthenticateAsync(http, IdentityConstants.ApplicationScheme).Returns(hasCookieSession
            ? AuthenticateResult.Success(new AuthenticationTicket(cookiePrincipal, IdentityConstants.ApplicationScheme))
            : AuthenticateResult.NoResult());
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        http.Features.Set<IScopedLog>(log);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.GetTwoFactorEnabledAsync(user).Returns(wasEnabled, false);
        users.SetTwoFactorEnabledAsync(user, false).Returns(IdentityResult.Success);
        users.SupportsUserTwoFactorRecoveryCodes.Returns(true);
        users.GenerateNewAuthenticatorKey().Returns("NEWKEY123456");
        users.GetAuthenticatorKeyAsync(user).Returns("NEWKEY123456");

        users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, "123456").Returns(true);
        var result = await controller.TwoFactorAuth(new TwoFactorRequest { ResetSharedKey = true, TwoFactorCode = "123456" });

        result.Should().BeOfType<Ok<TwoFactorResponse>>();
        await signInManager.DidNotReceive().SignOutAsync();
        await authService.DidNotReceiveWithAnyArgs().SignOutAsync(default!, default!, default!);
        http.Response.Headers.SetCookie.ToString().Contains("test-application=;").Should().Be(expectedSignOut);
        http.User.Identity!.IsAuthenticated.Should().Be(!expectedSignOut);
        await authService.Received(wasEnabled && (!bearerSucceededWithAppType || cookieSelected) ? 1 : 0)
            .AuthenticateAsync(http, IdentityConstants.ApplicationScheme);
        log.EventId.Should().Be(HostingLogEvents.IdentityFactorChanged.Id);
        log.EventOutcome.Should().Be("reset");
        if (expectedSignOut)
        {
            ((List<object>)log.GetLogs()["AdditionalEvents"]).Should().Equal(
                new ScopeEvent(HostingLogEvents.IdentityRevocation, "forced", "two_factor_disabled_sign_out"));
        }
        else
        {
            log.GetLogs().Should().NotContainKey("AdditionalEvents");
        }
    }

    [Theory]
    [DataInlineUnit]
    public async Task TwoFactorAuth_Should_Reject_Enrollment_With_Explicit_Code_Reset_Before_Writing(DrnTestContextUnit services)
    {
        using var users = CreateUserManager();
        var (controller, user, _) = CreateMfaController(services, users);
        users.GetTwoFactorEnabledAsync(user).Returns(false);

        var result = await controller.TwoFactorAuth(new TwoFactorRequest
        {
            Enable = true, TwoFactorCode = "123456", ResetRecoveryCodes = true
        });

        result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey("CannotEnableAndResetRecoveryCodes");
        await users.DidNotReceiveWithAnyArgs().SetTwoFactorEnabledAsync(default!, default);
        await users.DidNotReceiveWithAnyArgs().GenerateNewTwoFactorRecoveryCodesAsync(default!, default);
    }

    [Theory]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(true, true)]
    [DataInlineUnit(false, false)]
    public async Task TwoFactorAuth_When_GenerateRecoveryCodes_Returns_Null_Or_Empty_Should_Audit_Failure_And_Reject_ResetRecoveryCodes(
        DrnTestContextUnit services, bool resetRecoveryCodes, bool emptyInsteadOfNull)
    {
        using var users = CreateUserManager();
        var (controller, user, _) = CreateMfaController(services, users);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        controller.HttpContext.Features.Set<IScopedLog>(log);
        users.GetUserIdAsync(user).Returns(user.Id);
        IEnumerable<string>? generated = emptyInsteadOfNull ? [] : null;
        users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10).Returns(generated);

        if (resetRecoveryCodes)
        {
            users.GetTwoFactorEnabledAsync(user).Returns(true);

            users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, "123456").Returns(true);
            var result = await controller.TwoFactorAuth(new TwoFactorRequest { ResetRecoveryCodes = true, TwoFactorCode = "123456" });

            result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors
                .Should().ContainKey("RecoveryCodeGenerationFailed");
            await users.DidNotReceive().CountRecoveryCodesAsync(user);
            log.EventId.Should().Be(HostingLogEvents.IdentityRecovery.Id);
            log.EventOutcome.Should().Be("failed");
            log.EventReason.Should().Be("recovery_codes_generation_failed");
            log.GetLogs()["IdentityAuditUserId"].Should().Be(user.Id);
            return;
        }

        users.GetTwoFactorEnabledAsync(user).Returns(false, true);
        users.VerifyTwoFactorTokenAsync(user, Arg.Any<string>(), "123456").Returns(true);
        users.SetTwoFactorEnabledAsync(user, true).Returns(IdentityResult.Success);
        users.CountRecoveryCodesAsync(user).Returns(0);

        var enableResult = await controller.TwoFactorAuth(new TwoFactorRequest { Enable = true, TwoFactorCode = "123456" });

        var response = enableResult.Should().BeOfType<Ok<TwoFactorResponse>>().Which.Value!;
        response.IsTwoFactorEnabled.Should().BeTrue();
        response.RecoveryCodes.Should().BeNull();
        log.EventId.Should().Be(HostingLogEvents.IdentityFactorChanged.Id);
        log.EventOutcome.Should().Be("enabled");
        log.EventReason.Should().Be("authenticator_enabled");
        ((List<object>)log.GetLogs()["AdditionalEvents"]).Should().Equal(
            new ScopeEvent(HostingLogEvents.IdentityRecovery, "failed", "recovery_codes_generation_failed"));
    }

    [Theory]
    [DataInlineUnit(false, "InvalidTwoFactorCode")]
    [DataInlineUnit(true, "EnableFailed")]
    public async Task Rejected_Enrollment_Should_Not_Access_Recovery_Codes(
        DrnTestContextUnit services, bool validCode, string expectedError)
    {
        using var users = CreateUserManager();
        var (controller, user, _) = CreateMfaController(services, users);
        users.GetTwoFactorEnabledAsync(user).Returns(false);
        users.VerifyTwoFactorTokenAsync(user, Arg.Any<string>(), "123456").Returns(validCode);
        users.SetTwoFactorEnabledAsync(user, true).Returns(
            IdentityResult.Failed(new IdentityError { Code = "EnableFailed", Description = "Failed." }));

        var result = await controller.TwoFactorAuth(new TwoFactorRequest { Enable = true, TwoFactorCode = "123456" });

        result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey(expectedError);
        await users.Received(validCode ? 1 : 0).SetTwoFactorEnabledAsync(user, true);
        await users.DidNotReceive().CountRecoveryCodesAsync(user);
        await users.DidNotReceiveWithAnyArgs().GenerateNewTwoFactorRecoveryCodesAsync(default!, default);
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Enrollment_Should_Keep_Existing_Recovery_Codes_Even_When_The_Count_Fails(
        DrnTestContextUnit services, bool countFails)
    {
        using var users = CreateUserManager();
        var (controller, user, _) = CreateMfaController(services, users);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        controller.HttpContext.Features.Set<IScopedLog>(log);
        users.GetTwoFactorEnabledAsync(user).Returns(false, true);
        users.VerifyTwoFactorTokenAsync(user, Arg.Any<string>(), "123456").Returns(true);
        users.SetTwoFactorEnabledAsync(user, true).Returns(IdentityResult.Success);
        users.CountRecoveryCodesAsync(user).Returns(countFails
            ? Task.FromException<int>(new InvalidOperationException())
            : Task.FromResult(3));

        var result = await controller.TwoFactorAuth(new TwoFactorRequest { Enable = true, TwoFactorCode = "123456" });

        var response = result.Should().BeOfType<Ok<TwoFactorResponse>>().Which.Value!;
        response.IsTwoFactorEnabled.Should().BeTrue();
        response.SharedKey.Should().BeEmpty();
        response.RecoveryCodes.Should().BeNull();
        response.RecoveryCodesLeft.Should().Be(countFails ? 0 : 3);
        Received.InOrder(() =>
        {
            _ = users.SetTwoFactorEnabledAsync(user, true);
            _ = users.CountRecoveryCodesAsync(user);
        });
        await users.Received(1).CountRecoveryCodesAsync(user);
        await users.DidNotReceiveWithAnyArgs().GenerateNewTwoFactorRecoveryCodesAsync(default!, default);
        log.EventReason.Should().Be("authenticator_enabled");
        if (countFails)
            ((List<object>)log.GetLogs()["AdditionalEvents"]).Should().Equal(
                new ScopeEvent(HostingLogEvents.IdentityRecovery, "failed", "recovery_codes_count_failed"));
        else
            log.GetLogs().Should().NotContainKey("AdditionalEvents");
    }

    [Theory]
    [DataInlineUnit]
    public async Task Enrollment_Should_Propagate_Cancellation_While_Counting_Recovery_Codes(DrnTestContextUnit services)
    {
        using var users = CreateUserManager();
        var (controller, user, _) = CreateMfaController(services, users);
        users.GetTwoFactorEnabledAsync(user).Returns(false, true);
        users.VerifyTwoFactorTokenAsync(user, Arg.Any<string>(), "123456").Returns(true);
        users.SetTwoFactorEnabledAsync(user, true).Returns(IdentityResult.Success);
        users.CountRecoveryCodesAsync(user).Returns(Task.FromCanceled<int>(new CancellationToken(canceled: true)));

        Func<Task> enroll = () => controller.TwoFactorAuth(new TwoFactorRequest { Enable = true, TwoFactorCode = "123456" });

        await enroll.Should().ThrowAsync<OperationCanceledException>();
        await users.Received(1).SetTwoFactorEnabledAsync(user, true);
        await users.DidNotReceiveWithAnyArgs().GenerateNewTwoFactorRecoveryCodesAsync(default!, default);
    }

    [Theory]
    [DataInlineUnit(false, false)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(true, true)]
    public async Task Enrollment_Should_Report_Only_Successfully_Generated_Initial_Codes(
        DrnTestContextUnit services, bool supported, bool generationSucceeds)
    {
        using var users = CreateUserManager();
        var (controller, user, _) = CreateMfaController(services, users);
        users.GetTwoFactorEnabledAsync(user).Returns(false, true);
        users.VerifyTwoFactorTokenAsync(user, Arg.Any<string>(), "123456").Returns(true);
        users.SetTwoFactorEnabledAsync(user, true).Returns(IdentityResult.Success);
        users.SupportsUserTwoFactorRecoveryCodes.Returns(supported);
        users.CountRecoveryCodesAsync(user).Returns(0);
        if (generationSucceeds)
            users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10).Returns(["aaaaa-bbbbb", "ccccc-ddddd"]);
        else
            users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10)
                .Returns(Task.FromException<IEnumerable<string>?>(new InvalidOperationException()));

        var result = await controller.TwoFactorAuth(new TwoFactorRequest { Enable = true, TwoFactorCode = "123456" });

        var response = result.Should().BeOfType<Ok<TwoFactorResponse>>().Which.Value!;
        response.IsTwoFactorEnabled.Should().BeTrue();
        response.RecoveryCodesLeft.Should().Be(generationSucceeds ? 2 : 0);
        if (generationSucceeds)
            response.RecoveryCodes.Should().HaveCount(2);
        else
            response.RecoveryCodes.Should().BeNull();
        var expectedCounts = !supported ? 0 : generationSucceeds ? 1 : 2;
        await users.Received(expectedCounts).CountRecoveryCodesAsync(user);
        await users.Received(supported ? 1 : 0).GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
    }

    [Theory]
    [DataInlineUnit]
    public async Task TwoFactorAuth_When_Already_Enabled_Should_Skip_Duplicate_SetTwoFactorEnabled_And_Audit(DrnTestContextUnit services)
    {
        using var users = CreateUserManager();
        var (controller, user, _) = CreateMfaController(services, users);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        controller.HttpContext.Features.Set<IScopedLog>(log);
        users.GetTwoFactorEnabledAsync(user).Returns(true);
        users.VerifyTwoFactorTokenAsync(user, Arg.Any<string>(), "123456").Returns(true);
        users.CountRecoveryCodesAsync(user).Returns(5);

        var result = await controller.TwoFactorAuth(new TwoFactorRequest { Enable = true, TwoFactorCode = "123456" });

        var response = result.Should().BeOfType<Ok<TwoFactorResponse>>().Which.Value!;
        response.IsTwoFactorEnabled.Should().BeTrue();
        response.RecoveryCodesLeft.Should().Be(5);
        await users.DidNotReceive().SetTwoFactorEnabledAsync(Arg.Any<IdentityUser>(), Arg.Any<bool>());
        log.Event.Should().BeNull();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task ResetSetup_Should_Renew_Cookie_After_Stamp_Rotation_For_Both_Mandatory_Setup_And_Optional_Mfa(
        DrnTestContextUnit services, bool mandatorySetup)
    {
        var (controller, user, users, store, signInManager, authService, properties) =
            CreateResetSetupContext(services, mandatorySetup);
        using var managedUsers = users;
        var http = controller.HttpContext;
        var preFlight = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id)], IdentityConstants.ApplicationScheme));
        var renewed = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id)], IdentityConstants.ApplicationScheme));
        signInManager.CreateUserPrincipalAsync(user).Returns(preFlight, renewed);

        var result = await controller.TwoFactorAuth(new TwoFactorRequest { ResetSharedKey = true });

        var response = result.Should().BeOfType<Ok<TwoFactorResponse>>().Which.Value!;
        response.IsTwoFactorEnabled.Should().BeFalse();
        response.SharedKey.Should().Be("NEWKEY123456");
        await store.Received(1).SetAuthenticatorKeyAsync(user, "NEWKEY123456", Arg.Any<CancellationToken>());
        await users.Received(1).SetTwoFactorEnabledAsync(user, false);
        await authService.Received(1).SignInAsync(http, IdentityConstants.ApplicationScheme, renewed, properties);
        MfaPrincipal.HasState(renewed, MfaClaimValues.MfaSetupRequired).Should().Be(mandatorySetup);
    }

    [Theory]
    [DataInlineUnit("missing-setup-cookie")]
    [DataInlineUnit("other-account")]
    [DataInlineUnit("mismatched-pending-state")]
    [DataInlineUnit("stale-stamp")]
    [DataInlineUnit("invalid-pre-renewal")]
    [DataInlineUnit("invalid-post-renewal")]
    public async Task ResetSetup_Should_Audit_And_Return_InvalidToken_Before_Writing_When_Cookie_Or_Renewal_Is_Invalid(
        DrnTestContextUnit services, string scenario)
    {
        var (controller, user, users, store, signInManager, authService, _) =
            CreateResetSetupContext(services, mandatorySetup: true, scenario);
        using var managedUsers = users;
        var http = controller.HttpContext;
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        http.Features.Set<IScopedLog>(log);
        var matching = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id)], IdentityConstants.ApplicationScheme));
        var wrongUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "other-user")], IdentityConstants.ApplicationScheme));
        signInManager.CreateUserPrincipalAsync(user).Returns(
            scenario == "invalid-pre-renewal" ? wrongUser : matching,
            wrongUser);

        var result = await controller.TwoFactorAuth(new TwoFactorRequest { ResetSharedKey = true });

        var errors = result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors;
        errors.Should().ContainKey("InvalidToken").And.NotContainKey("InvalidTwoFactorCode");
        log.Event.Should().Be(new ScopeEvent(HostingLogEvents.IdentityFactorChanged, "failed", "authenticator_setup_reset_write_failed"));
        var expectedWrites = scenario == "invalid-post-renewal" ? 1 : 0;
        await store.Received(expectedWrites).SetAuthenticatorKeyAsync(user, Arg.Any<string>(), Arg.Any<CancellationToken>());
        await users.Received(expectedWrites).SetTwoFactorEnabledAsync(user, false);
        await authService.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
    }

    [Theory]
    [DataInlineUnit("missing-setup-cookie")]
    [DataInlineUnit("mismatched-pending-state")]
    public async Task GetOrCreateAuthenticatorKeyAsync_Should_Reject_Missing_Or_Mismatched_Setup_Cookie_Before_Rotating_Key(
        DrnTestContextUnit services, string scenario)
    {
        var (controller, user, users, _, signInManager, authService, _) =
            CreateResetSetupContext(services, mandatorySetup: true, scenario);
        using var managedUsers = users;
        users.GetAuthenticatorKeyAsync(user).Returns((string?)null);

        var provision = await IdentityMfaPolicy.GetOrCreateAuthenticatorKeyAsync(controller.HttpContext, signInManager, user);

        provision.Result.Succeeded.Should().BeFalse();
        provision.Result.Errors.Should().ContainSingle().Which.Code.Should().Be(users.ErrorDescriber.InvalidToken().Code);
        provision.Key.Should().BeNull();
        await users.DidNotReceive().ResetAuthenticatorKeyAsync(user);
        await authService.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
    }

    private readonly record struct ResetSetupContext(ManagementProbeController Controller, IdentityUser User, UserManager<IdentityUser> Users,
        IStagedIdentityStore<IdentityUser> Store, SignInManager<IdentityUser> SignInManager,
        [property: Sensitive, IgnoreLog] IAuthenticationService AuthService,
        AuthenticationProperties Properties);

    private static ResetSetupContext CreateResetSetupContext(DrnTestContextUnit services, bool mandatorySetup, string? scenario = null)
    {
        var store = Substitute.For<IStagedIdentityStore<IdentityUser>, IIdentityAttemptStore<IdentityUser>>();
        var users = IdentityManagerSubstitutes.CreateUserManager(store);
        var authService = Substitute.For<IAuthenticationService>();
        services.ServiceCollection.AddSingleton(authService);
        var (controller, user, signInManager) = CreateMfaController(services, users, IdentityConstants.ApplicationScheme, enforceMfa: mandatorySetup);
        var http = controller.HttpContext;
        List<Claim> userClaims = [new Claim(ClaimTypes.NameIdentifier, user.Id)];
        if (mandatorySetup)
            userClaims.Add(new Claim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaSetupRequired));
        http.User = new ClaimsPrincipal(new ClaimsIdentity(userClaims, IdentityConstants.ApplicationScheme));
        var properties = new AuthenticationProperties { AllowRefresh = !mandatorySetup, ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) };

        Claim[] cookieClaims = scenario switch
        {
            "other-account" =>
            [
                new Claim(ClaimTypes.NameIdentifier, "other-user"),
                new Claim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaSetupRequired)
            ],
            "mismatched-pending-state" => [new Claim(ClaimTypes.NameIdentifier, user.Id)],
            _ => [.. userClaims]
        };
        var cookiePrincipal = scenario == null
            ? http.User
            : new ClaimsPrincipal(new ClaimsIdentity(cookieClaims, IdentityConstants.ApplicationScheme));
        authService.AuthenticateAsync(http, IdentityConstants.ApplicationScheme).Returns(scenario == "missing-setup-cookie"
            ? AuthenticateResult.NoResult()
            : AuthenticateResult.Success(new AuthenticationTicket(cookiePrincipal, properties, IdentityConstants.ApplicationScheme)));
        users.SupportsUserSecurityStamp.Returns(true);
        users.GetTwoFactorEnabledAsync(user).Returns(false);
        users.SetTwoFactorEnabledAsync(user, false).Returns(IdentityResult.Success);
        users.GenerateNewAuthenticatorKey().Returns("NEWKEY123456");
        users.GetAuthenticatorKeyAsync(user).Returns("NEWKEY123456");
        signInManager.ValidateSecurityStampAsync(cookiePrincipal).Returns(scenario == "stale-stamp" ? (IdentityUser?)null : user);
        return new(controller, user, users, store, signInManager, authService, properties);
    }
}
