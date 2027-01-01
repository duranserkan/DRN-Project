using System.Diagnostics;
using System.Text.Json;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute.Extensions;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Auth;

public partial class DrnSignInManagerTests
{
    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Recovery_Code_SignIn_Should_Track_Lockout_And_Block_Locked_Out_Accounts(bool lockoutEnabled)
    {
        var config = AuthenticationClaimConfig.Default;
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Debug);
        using var fixture = new SignInFixture(config, logger, enableLockout: true,
            configureOptions: options => options.Lockout.MaxFailedAccessAttempts = 2);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        fixture.User.LockoutEnabled = lockoutEnabled;
        fixture.SetPendingTwoFactorUser();

        var first = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("   ");
        await fixture.RecoveryStore.DidNotReceiveWithAnyArgs().RedeemCodeAsync(default!, default!, default);
        first.Succeeded.Should().BeFalse();
        first.IsLockedOut.Should().BeFalse();
        fixture.User.AccessFailedCount.Should().Be(lockoutEnabled ? 1 : 0);

        var second = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("invalid-recovery");
        second.Succeeded.Should().BeFalse();
        second.IsLockedOut.Should().Be(lockoutEnabled);
        (fixture.User.LockoutEnd != null).Should().Be(lockoutEnabled);

        var third = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery");
        third.Succeeded.Should().Be(!lockoutEnabled);
        third.IsLockedOut.Should().Be(lockoutEnabled);
        var expectedRedemptions = lockoutEnabled ? 0 : 1;
        fixture.Manager.VerifiedSignIns.Should().Be(expectedRedemptions);
        await fixture.RecoveryStore.Received(expectedRedemptions)
            .RedeemCodeAsync(fixture.User, "valid-recovery", Arg.Any<CancellationToken>());

        var lockoutEntries = logger.ByEvent(HostingLogEvents.IdentityAccountLockedOut);
        var signInFailedEntries = logger.ByEvent(HostingLogEvents.IdentitySignInFailed);
        var recoveryEntries = logger.ByEvent(HostingLogEvents.IdentityRecovery);
        var logs = log.GetLogs();
        log.HasWarning.Should().BeFalse();
        log.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
        log.EventOutcome.Should().Be("failed");
        log.EventReason.Should().Be("invalid_credentials");
        logs["IdentityAuditUserId"].Should().Be(fixture.User.Id);
        logs["IdentitySignInFailureStage"].Should().Be("RecoveryCode");
        signInFailedEntries.Should().HaveCount(2);
        signInFailedEntries[0].Property("SignInStage").Should().Be("RecoveryCode");
        signInFailedEntries[0].Property("AccessFailedCount").Should().Be(lockoutEnabled ? 1 : 0);
        signInFailedEntries[1].Property("AccessFailedCount").Should().Be(lockoutEnabled ? 2 : 0);
        if (lockoutEnabled)
        {
            logs["IdentityAccessFailedCount"].Should().Be(1);
            lockoutEntries.Should().HaveCount(2);
            foreach (var entry in lockoutEntries)
            {
                entry.Level.Should().Be(LogLevel.Warning);
                entry.Property("UserId").Should().Be(fixture.User.Id);
                entry.Property("EventOutcome").Should().Be("locked_out");
                entry.Property("EventReason").Should().Be("account_locked_out");
                entry.Property("CorrelationId").Should().Be(log.CorrelationId);
            }
            int[] auditEventIds =
            [
                HostingLogEvents.IdentityAccountLockedOut.Id,
                HostingLogEvents.IdentitySignInFailed.Id,
                HostingLogEvents.IdentityRecovery.Id
            ];
            var lockoutDiagnostics = logger.Entries.Where(entry =>
                entry.Level == LogLevel.Debug &&
                !auditEventIds.Contains(entry.EventId.Id) &&
                entry.Message.Contains("locked out", StringComparison.OrdinalIgnoreCase));
            lockoutDiagnostics.Should().HaveCount(2);
            recoveryEntries.Should().HaveCount(2);
            foreach (var failed in recoveryEntries)
            {
                failed.Level.Should().Be(LogLevel.Warning);
                failed.Property("UserId").Should().Be(fixture.User.Id);
                failed.Property("EventOutcome").Should().Be("failed");
                failed.Property("EventReason").Should().Be("recovery_code_failed");
                failed.Property("CorrelationId").Should().Be(log.CorrelationId);
            }
            ((List<object>)logs["AdditionalEvents"]).Should().Equal(
                new ScopeEvent(HostingLogEvents.IdentityRecovery, "failed", "recovery_code_failed"),
                new ScopeEvent(HostingLogEvents.IdentitySignInFailed, "failed", "invalid_credentials"),
                new ScopeEvent(HostingLogEvents.IdentityRecovery, "failed", "recovery_code_failed"),
                new ScopeEvent(HostingLogEvents.IdentityAccountLockedOut, "locked_out", "account_locked_out"),
                new ScopeEvent(HostingLogEvents.IdentityAccountLockedOut, "locked_out", "account_locked_out"));
            JsonSerializer.SerializeToElement(logs["IdentitySignInEvents"]).EnumerateArray()
                .Count(entry => entry.GetProperty("EventName").GetString() == nameof(HostingLogEvents.IdentityAccountLockedOut)).Should().Be(2);
        }
        else
        {
            logs.Should().NotContainKey("IdentityAccessFailedCount");
            lockoutEntries.Should().BeEmpty();
            recoveryEntries.Should().HaveCount(3);
            foreach (var failed in recoveryEntries.Take(2))
            {
                failed.Level.Should().Be(LogLevel.Warning);
                failed.Property("UserId").Should().Be(fixture.User.Id);
                failed.Property("EventOutcome").Should().Be("failed");
                failed.Property("EventReason").Should().Be("recovery_code_failed");
                failed.Property("CorrelationId").Should().Be(log.CorrelationId);
            }
            var redeemed = recoveryEntries[2];
            redeemed.Level.Should().Be(LogLevel.Warning);
            redeemed.Property("UserId").Should().Be(fixture.User.Id);
            redeemed.Property("EventOutcome").Should().Be("redeemed");
            redeemed.Property("EventReason").Should().Be("recovery_code_redeemed");
            redeemed.Property("CorrelationId").Should().Be(log.CorrelationId);
            ((List<object>)logs["AdditionalEvents"]).Should().Equal(
                new ScopeEvent(HostingLogEvents.IdentityRecovery, "failed", "recovery_code_failed"),
                new ScopeEvent(HostingLogEvents.IdentitySignInFailed, "failed", "invalid_credentials"),
                new ScopeEvent(HostingLogEvents.IdentityRecovery, "failed", "recovery_code_failed"),
                new ScopeEvent(HostingLogEvents.IdentityRecovery, "redeemed", "recovery_code_redeemed"),
                new ScopeEvent(HostingLogEvents.IdentitySignInSucceeded, "completed", "recovery_code_sign_in"));
        }
    }

    [Fact]
    public async Task Recovery_Code_SignIn_Should_Reset_AccessFailedCount_After_Prior_Failure_On_Valid_Code()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Warning);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger, enableLockout: true,
            configureOptions: options => options.Lockout.MaxFailedAccessAttempts = 2);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        fixture.User.LockoutEnabled = true;
        fixture.SetPendingTwoFactorUser();

        var failed = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("invalid-recovery");
        failed.Succeeded.Should().BeFalse();
        fixture.User.AccessFailedCount.Should().Be(1);

        var succeeded = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery");
        succeeded.Succeeded.Should().BeTrue();
        fixture.User.AccessFailedCount.Should().Be(0);
        fixture.Manager.VerifiedSignIns.Should().Be(1);
        logger.ByEvent(HostingLogEvents.IdentityRecovery).Should().HaveCount(2);
        logger.ByEvent(HostingLogEvents.IdentityRecovery)[1].Property("EventOutcome").Should().Be("redeemed");
        logger.ByEvent(HostingLogEvents.IdentityAccountLockedOut).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Recovery_Code_SignIn_Should_Use_SameRequest_Cached_TwoFactor_User_Without_Incoming_Cookie(bool reachLockout)
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Warning);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger, enableLockout: true,
            configureOptions: options => options.Lockout.MaxFailedAccessAttempts = 2,
            enablePasswordTwoFactor: true);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        fixture.User.LockoutEnabled = true;
        fixture.Authentication.AuthenticateAsync(fixture.Http, Arg.Any<string>()).Returns(AuthenticateResult.NoResult());

        var passwordResult = await fixture.Manager.PasswordSignInAsync(fixture.User, "Password!1", isPersistent: false, lockoutOnFailure: true);
        passwordResult.RequiresTwoFactor.Should().BeTrue();

        var firstFailure = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("invalid-recovery");
        firstFailure.Succeeded.Should().BeFalse();
        firstFailure.IsLockedOut.Should().BeFalse();
        fixture.User.AccessFailedCount.Should().Be(1);

        if (reachLockout)
        {
            var secondFailure = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("invalid-recovery");
            secondFailure.IsLockedOut.Should().BeTrue();
            fixture.User.LockoutEnd.Should().NotBeNull();
            fixture.Manager.VerifiedSignIns.Should().Be(0);
            logger.ByEvent(HostingLogEvents.IdentityAccountLockedOut).Should().ContainSingle();
            logger.ByEvent(HostingLogEvents.IdentitySignInFailed).Should().HaveCount(2)
                .And.AllSatisfy(entry => entry.Property("EventReason").Should().Be("invalid_credentials"));
            return;
        }

        var succeeded = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery");
        succeeded.Succeeded.Should().BeTrue();
        fixture.User.AccessFailedCount.Should().Be(0);
        fixture.Manager.VerifiedSignIns.Should().Be(1);
        logger.ByEvent(HostingLogEvents.IdentitySignInFailed).Should().ContainSingle()
            .Which.Property("EventReason").Should().Be("invalid_credentials");
        logger.ByEvent(HostingLogEvents.IdentityRecovery).Should().HaveCount(2);
        logger.ByEvent(HostingLogEvents.IdentityRecovery)[1].Property("EventOutcome").Should().Be("redeemed");
        await fixture.Authentication.Received(1).SignInAsync(fixture.Http, IdentityConstants.ApplicationScheme,
            Arg.Is<ClaimsPrincipal>(principal => principal.FindFirstValue(ClaimTypes.NameIdentifier) == fixture.User.Id &&
                                                principal.HasClaim(AuthClaimTypes.AuthenticationMethods, MfaClaimValues.Amr)),
            Arg.Any<AuthenticationProperties?>());
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Recovery_Code_SignIn_Should_Reject_Missing_Pending_User_And_Disallowed_Account(bool hasPendingUser)
    {
        var config = AuthenticationClaimConfig.Default;
        using var fixture = new SignInFixture(config, enableLockout: true,
            configureOptions: options => options.SignIn.RequireConfirmedAccount = true);
        fixture.User.LockoutEnabled = true;
        fixture.Confirmation.IsConfirmedAsync(Arg.Any<UserManager<IdentityUser>>(), fixture.User).Returns(false);
        if (hasPendingUser)
            fixture.SetPendingTwoFactorUser();
        else
            fixture.Authentication.AuthenticateAsync(fixture.Http, IdentityConstants.TwoFactorUserIdScheme)
                .Returns(AuthenticateResult.NoResult());

        var result = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery");

        result.Succeeded.Should().BeFalse();
        result.IsNotAllowed.Should().Be(hasPendingUser);
        fixture.User.AccessFailedCount.Should().Be(0);
        fixture.Manager.VerifiedSignIns.Should().Be(0);
        await fixture.RecoveryStore.DidNotReceiveWithAnyArgs().RedeemCodeAsync(default!, default!, default);
        await fixture.Authentication.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Password_Challenge_Should_Reject_Missing_Or_Mismatched_Cookie_Evidence(bool differentAccount)
    {
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default);
        var scheme = IdentityConstants.TwoFactorUserIdScheme;
        AuthenticateResult Ticket(string id)
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, id)], scheme);
            return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), scheme));
        }

        // Identity resolves the pending user first. The provider check still needs the same account's ticket.
        fixture.Authentication.AuthenticateAsync(fixture.Http, scheme)
            .Returns(Ticket(fixture.User.Id), differentAccount ? Ticket("other-user") : AuthenticateResult.NoResult());

        (await fixture.Manager.GetPasswordChallengeUserAsync()).Should().BeNull();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Same_Request_External_Recovery_Should_Use_The_Challenging_Provider_And_Ignore_An_Incoming_Cookie(bool staleExternal)
    {
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, enablePasswordTwoFactor: true);
        fixture.Schemes.GetSchemeAsync(IdentityConstants.ExternalScheme).Returns(new AuthenticationScheme(
            IdentityConstants.ExternalScheme, null, typeof(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationHandler)));
        var store = (IUserLoginStore<IdentityUser>)fixture.Http.RequestServices.GetRequiredService<IUserStore<IdentityUser>>();
        store.FindByLoginAsync("CurrentProvider", "account", Arg.Any<CancellationToken>()).Returns(fixture.User);
        var scheme = IdentityConstants.TwoFactorUserIdScheme;
        fixture.SetPendingTwoFactorUser(staleExternal ? "PreviousProvider" : null);

        var challenge = await fixture.Manager.ExternalLoginSignInAsync("CurrentProvider", "account", isPersistent: false);
        challenge.RequiresTwoFactor.Should().BeTrue();
        (await fixture.Manager.GetPasswordChallengeUserAsync()).Should().BeNull();
        var result = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery");

        result.Succeeded.Should().BeTrue();
        await fixture.Authentication.DidNotReceive().AuthenticateAsync(fixture.Http, scheme);
        await fixture.Authentication.Received(1).SignOutAsync(fixture.Http, IdentityConstants.ExternalScheme, Arg.Any<AuthenticationProperties?>());
        await fixture.Authentication.Received(1).SignInAsync(fixture.Http, IdentityConstants.ApplicationScheme,
            Arg.Is<ClaimsPrincipal>(principal => principal.HasClaim(ClaimTypes.AuthenticationMethod, "CurrentProvider") &&
                !principal.HasClaim(ClaimTypes.AuthenticationMethod, "PreviousProvider")), Arg.Any<AuthenticationProperties?>());
    }

    [Fact]
    public async Task Inline_Bearer_Recovery_Should_Complete_Without_Cookie_Schemes()
    {
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, enablePasswordTwoFactor: true);
        fixture.Manager.AuthenticationScheme = IdentityConstants.BearerScheme;
        var challenge = await fixture.Manager.PasswordSignInAsync(fixture.User, "Password!1", false, true);
        challenge.RequiresTwoFactor.Should().BeTrue();

        var result = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery");

        result.Succeeded.Should().BeTrue();
        await fixture.RecoveryStore.Received(1).RedeemCodeAsync(fixture.User, "valid-recovery", Arg.Any<CancellationToken>());
        await fixture.Authentication.DidNotReceiveWithAnyArgs().SignOutAsync(default!, default, default);
        await fixture.Authentication.Received(1).SignInAsync(fixture.Http, IdentityConstants.BearerScheme,
            Arg.Any<ClaimsPrincipal>(), Arg.Any<AuthenticationProperties?>());
    }

    [Fact]
    public async Task SameRequest_Password_And_Recovery_Login_Should_Not_Copy_Incoming_Cookie_External_Provider()
    {
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, enablePasswordTwoFactor: true);
        var otherUserPending = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "other-user"),
            new Claim(ClaimTypes.AuthenticationMethod, "ExternalIdP")
        ], IdentityConstants.TwoFactorUserIdScheme));
        fixture.Authentication.AuthenticateAsync(fixture.Http, IdentityConstants.TwoFactorUserIdScheme)
            .Returns(AuthenticateResult.Success(new AuthenticationTicket(otherUserPending, IdentityConstants.TwoFactorUserIdScheme)));

        var passwordResult = await fixture.Manager.PasswordSignInAsync(fixture.User, "Password!1", isPersistent: false, lockoutOnFailure: true);
        passwordResult.RequiresTwoFactor.Should().BeTrue();
        (await fixture.Manager.GetPasswordChallengeUserAsync()).Should().BeSameAs(fixture.User);

        var recoveryResult = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery");
        recoveryResult.Succeeded.Should().BeTrue();
        await fixture.Authentication.DidNotReceive().SignOutAsync(fixture.Http, IdentityConstants.ExternalScheme, Arg.Any<AuthenticationProperties?>());
        await fixture.Authentication.Received(1).SignInAsync(fixture.Http, IdentityConstants.ApplicationScheme,
            Arg.Is<ClaimsPrincipal>(principal =>
                principal.FindFirstValue(ClaimTypes.NameIdentifier) == fixture.User.Id &&
                principal.HasClaim(AuthClaimTypes.AuthenticationMethods, MfaClaimValues.Amr) &&
                !principal.HasClaim(ClaimTypes.AuthenticationMethod, "ExternalIdP")),
            Arg.Any<AuthenticationProperties?>());
    }

    [Theory]
    [DataInlineUnit(true, "conflict")]
    [DataInlineUnit(false, "conflict")]
    [DataInlineUnit(true, "mixed")]
    [DataInlineUnit(true, "empty")]
    [DataInlineUnit(true, "counter")]
    public async Task Recovery_Write_Failure_Should_Report_Unavailable_Once_Without_An_Invalid_Code_Audit(
        bool transactional, string failure)
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Warning);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger,
            enableLockout: true, enablePasswordTwoFactor: transactional);
        fixture.User.LockoutEnabled = true;
        fixture.SetPendingTwoFactorUser();
        var store = fixture.Http.RequestServices.GetRequiredService<IUserStore<IdentityUser>>();
        var errors = fixture.Manager.UserManager.ErrorDescriber;
        var failed = failure switch
        {
            "mixed" => IdentityResult.Failed(errors.RecoveryCodeRedemptionFailed(), errors.ConcurrencyFailure()),
            "empty" => IdentityResult.Failed(),
            _ => IdentityResult.Failed(errors.ConcurrencyFailure())
        };
        store.UpdateAsync(fixture.User, Arg.Any<CancellationToken>()).Returns(failed);
        var invalid = failure == "counter";
        var result = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync(invalid ? "invalid-recovery" : "valid-recovery");

        result.Succeeded.Should().BeFalse();
        result.IsLockedOut.Should().BeFalse();
        await store.Received(1).UpdateAsync(fixture.User, Arg.Any<CancellationToken>());
        await ((IUserLockoutStore<IdentityUser>)store).Received(invalid ? 1 : 0)
            .IncrementAccessFailedCountAsync(fixture.User, Arg.Any<CancellationToken>());
        var entry = logger.ByEvent(HostingLogEvents.IdentitySignInFailed).Should().ContainSingle().Which;
        entry.Property("SignInStage").Should().Be("RecoveryCode");
        entry.Property("EventReason").Should().Be("verification_unavailable");
        entry.Property("AccessFailedCount").Should().BeNull();
        logger.ByEvent(HostingLogEvents.IdentityRecovery).Should().BeEmpty();
        logger.ByEvent(HostingLogEvents.IdentityAccountLockedOut).Should().BeEmpty();
        await fixture.Authentication.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
    }

    [Fact]
    public async Task Recovery_Code_SignIn_When_Lockout_Reset_Fails_Should_Audit_Failure()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Warning);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger, enableLockout: true);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        fixture.User.AccessFailedCount = 1;
        fixture.SetPendingTwoFactorUser();

        var store = fixture.Http.RequestServices.GetRequiredService<IUserStore<IdentityUser>>();
        store.UpdateAsync(fixture.User, Arg.Any<CancellationToken>()).Returns(
            IdentityResult.Success,
            IdentityResult.Failed(new IdentityError { Code = "ConcurrencyFailure", Description = "Conflict" }));

        var result = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery");

        result.Succeeded.Should().BeFalse();
        var entry = logger.ByEvent(HostingLogEvents.IdentityRecovery).Should().ContainSingle().Which;
        entry.Property("EventOutcome").Should().Be("failed");
        entry.Property("EventReason").Should().Be("recovery_lockout_reset_failed");
        log.EventReason.Should().Be("recovery_lockout_reset_failed");
    }
}
