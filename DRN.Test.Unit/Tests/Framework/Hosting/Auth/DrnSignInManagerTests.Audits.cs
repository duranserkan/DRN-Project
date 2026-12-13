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
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Identity;
using Sample.Hosted.Settings;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Auth;

public partial class DrnSignInManagerTests
{
    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task LogSignInFailureAsync_Should_Log_Stage_Reason_UserId_And_Attempts_Into_Logger_And_ScopedLog(bool knownUser)
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Warning);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger, enableLockout: true);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        fixture.User.AccessFailedCount = 2;

        var reason = knownUser ? "invalid_credentials" : "unknown_account";
        await fixture.Manager.LogSignInFailureAsync(knownUser ? fixture.User : null, "Password", reason, fixture.Http);

        var entry = logger.ByEvent(HostingLogEvents.IdentitySignInFailed).Should().ContainSingle().Which;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Property("UserId").Should().Be(knownUser ? fixture.User.Id : "unknown");
        entry.Property("EventOutcome").Should().Be("failed");
        entry.Property("EventReason").Should().Be(reason);
        entry.Property("SignInStage").Should().Be("Password");
        entry.Property("AccessFailedCount").Should().Be(knownUser ? 2 : 0);
        entry.Property("CorrelationId").Should().Be(log.CorrelationId);

        var logs = log.GetLogs();
        log.HasWarning.Should().BeFalse();
        log.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
        log.EventOutcome.Should().Be("failed");
        log.EventReason.Should().Be(reason);
        logs["IdentitySignInFailureStage"].Should().Be("Password");
        JsonSerializer.SerializeToElement(logs["IdentitySignInEvents"]).EnumerateArray()
            .Count(item => item.GetProperty("EventName").GetString() == nameof(HostingLogEvents.IdentitySignInFailed)).Should().Be(1);
        if (knownUser)
        {
            logs["IdentityAuditUserId"].Should().Be(fixture.User.Id);
            logs["IdentityAccessFailedCount"].Should().Be(2);
        }
        else
        {
            logs.Should().NotContainKey("IdentityAuditUserId");
            logs.Should().NotContainKey("IdentityAccessFailedCount");
        }
    }

    [Fact]
    public async Task Failed_Recovery_Should_Count_The_Attempt_Even_When_Audit_Lookup_Fails()
    {
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, enableLockout: true);
        fixture.User.LockoutEnabled = true;
        fixture.SetPendingTwoFactorUser();
        var store = (IUserLockoutStore<IdentityUser>)fixture.RecoveryStore;
        store.GetAccessFailedCountAsync(fixture.User, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<int>(new InvalidOperationException()));

        var result = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("invalid-recovery");

        result.Succeeded.Should().BeFalse();
        fixture.User.AccessFailedCount.Should().Be(1);
    }

    [Fact]
    public async Task Audit_Lookup_Failures_Should_Remain_Distinct_From_Zero_Attempts_And_Unknown_Users()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>();
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger, enableLockout: true);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        var store = fixture.Http.RequestServices.GetRequiredService<IUserStore<IdentityUser>>();
        store.GetUserIdAsync(fixture.User, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<string>(new InvalidOperationException("private subject")));
        ((IUserLockoutStore<IdentityUser>)store).GetAccessFailedCountAsync(fixture.User, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<int>(new InvalidOperationException("private count")));

        await fixture.Manager.LogSignInFailureAsync(fixture.User, "Password", "invalid_credentials", fixture.Http);

        var entry = logger.ByEvent(HostingLogEvents.IdentitySignInFailed).Should().ContainSingle().Which;
        entry.Property("UserId").Should().Be("unavailable");
        entry.Property("AccessFailedCount").Should().BeNull();
        entry.Message.Should().NotContain("private");
        log.HasWarning.Should().BeTrue();
        var fields = log.GetLogs();
        fields["IdentityAuditCaptureUnavailable"].Should().Be(true);
        fields.Should().NotContainKey("IdentityAuditUserId").And.NotContainKey("IdentityAccessFailedCount");
        JsonSerializer.Serialize(fields).Should().NotContain("private subject").And.NotContain("private count");
    }

    [Fact]
    public async Task IdentityManagerLogging_Should_Isolate_Failing_Diagnostic_Sinks()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>();
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger, enableLockout: true);
        var failingLog = Substitute.For<IScopedLog>();
        failingLog.TraceId.Returns(_ => throw new InvalidOperationException("sink failure"));
        failingLog.When(log => log.WithEvent(Arg.Any<ScopeEvent>())).Do(_ => throw new InvalidOperationException("sink failure"));
        fixture.Http.Features.Set(failingLog);

        var act = async () =>
        {
            await fixture.Manager.LogIdentityEventAsync(fixture.User, HostingLogEvents.IdentityFactorChanged,
                "disabled", "authenticator_disabled", LogLevel.Warning, fixture.Http);
            await fixture.Manager.LogIdentityEventAsync(fixture.User, HostingLogEvents.IdentityRevocation,
                "completed", "password_changed", LogLevel.Information, fixture.Http);
        };

        await act.Should().NotThrowAsync();
        logger.ByEvent(HostingLogEvents.IdentityFactorChanged).Should().ContainSingle();
        logger.ByEvent(HostingLogEvents.IdentityRevocation).Should().ContainSingle();
    }

    [Fact]
    public async Task IdentityAuditLogging_Should_Use_W3C_TraceId_Only_And_Never_Emit_Zero_TraceId()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>();
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger);
        var previous = Activity.Current;
        Activity.Current = null;
        try
        {
            using (var hierarchical = new Activity("non-w3c-audit"))
            {
                hierarchical.SetIdFormat(ActivityIdFormat.Hierarchical);
                hierarchical.Start();
                await fixture.Manager.LogIdentityEventAsync(fixture.User, HostingLogEvents.IdentityRecovery,
                    "failed", "recovery_code_failed", LogLevel.Warning, fixture.Http);
            }

            logger.Entries[0].Property("TraceId").Should().BeNull();

            string expectedW3CTraceId;
            using (var w3c = new Activity("w3c-audit"))
            {
                w3c.SetIdFormat(ActivityIdFormat.W3C);
                w3c.Start();
                expectedW3CTraceId = w3c.TraceId.ToString();
                await fixture.Manager.LogIdentityEventAsync(fixture.User, HostingLogEvents.IdentityRecovery,
                    "redeemed", "recovery_code_redeemed", LogLevel.Warning, fixture.Http);
            }

            logger.Entries[1].Property("TraceId").Should().Be(expectedW3CTraceId);

            using var settings = SettingsProvider.Development();
            var scopedLogWithoutTrace = new ScopedLog(settings);
            scopedLogWithoutTrace.TraceId.Should().BeNull();
            fixture.Http.Features.Set<IScopedLog>(scopedLogWithoutTrace);
            using (var laterW3C = new Activity("later-w3c-audit"))
            {
                laterW3C.SetIdFormat(ActivityIdFormat.W3C);
                laterW3C.Start();
                await fixture.Manager.LogIdentityEventAsync(fixture.User, HostingLogEvents.IdentityRevocation,
                    "completed", "sign_out", LogLevel.Information, fixture.Http);
            }

            logger.Entries[2].Property("TraceId").Should().BeNull();
            logger.Entries[2].Property("CorrelationId").Should().Be(scopedLogWithoutTrace.CorrelationId);
        }
        finally
        {
            Activity.Current = previous;
        }
    }

    [Fact]
    public void Principal_Audit_Should_Reject_An_Anonymous_Or_Conflicting_Native_Id()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>();
        var config = new AuthenticationClaimConfig { Subject = new("uid", "sub") };
        using var fixture = new SignInFixture(config, logger);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        var identity = new ClaimsIdentity([new Claim("uid", "verified")], IdentityConstants.ApplicationScheme);
        var shadow = new ClaimsIdentity([new Claim("uid", "untrusted")]);
        var conflict = new ClaimsIdentity([new Claim("sub", "other")], "other-scheme");

        Audit(new ClaimsPrincipal([shadow, identity]));
        Audit(new ClaimsPrincipal([identity, conflict]));

        log.GetLogs().Should().NotContainKey("IdentityAuditUserId");
        logger.ByEvent(HostingLogEvents.IdentityRevocation).Select(item => item.Property("UserId"))
            .Should().Equal("unknown", "unknown");
        Audit(new ClaimsPrincipal(identity));
        log.GetLogs()["IdentityAuditUserId"].Should().Be("verified");

        void Audit(ClaimsPrincipal principal) => fixture.Manager.LogIdentityEvent(principal, HostingLogEvents.IdentityRevocation,
            "completed", "sign_out", httpContext: fixture.Http);
    }

    [Fact]
    public async Task IdentityAuditLogging_Should_Record_First_NonEmpty_IdentityAuditUserId_Without_Overwriting()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>();
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger);
        using var settings = SettingsProvider.Development();

        var anonymousOnlyLog = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(anonymousOnlyLog);
        await fixture.Manager.LogSignInFailureAsync(user: null, "TwoFactor", "missing_two_factor_session", fixture.Http);
        anonymousOnlyLog.GetLogs().Should().NotContainKey("IdentityAuditUserId");

        var anonymousPrimaryLog = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(anonymousPrimaryLog);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "user-2")], IdentityConstants.ApplicationScheme));

        await fixture.Manager.LogSignInFailureAsync(user: null, "TwoFactor", "missing_two_factor_session", fixture.Http);
        fixture.Manager.LogIdentityEvent(principal, HostingLogEvents.IdentityRevocation,
            "forced", "expired_two_factor_sign_out", LogLevel.Warning, fixture.Http);
        await fixture.Manager.LogIdentityEventAsync(new IdentityUser { Id = "other-user" }, HostingLogEvents.IdentityRecovery,
            "completed", "later_event", LogLevel.Information, fixture.Http);

        anonymousPrimaryLog.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
        var anonymousLogs = anonymousPrimaryLog.GetLogs();
        anonymousLogs["IdentityAuditUserId"].Should().Be("user-2");
        ((List<object>)anonymousLogs["AdditionalEvents"]).Should().Equal(
            new ScopeEvent(HostingLogEvents.IdentityRevocation, "forced", "expired_two_factor_sign_out"),
            new ScopeEvent(HostingLogEvents.IdentityRecovery, "completed", "later_event"));
        logger.ByEvent(HostingLogEvents.IdentityRevocation).Should().ContainSingle()
            .Which.Property("UserId").Should().Be("user-2");

        var identifiedPrimaryLog = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(identifiedPrimaryLog);
        await fixture.Manager.LogIdentityEventAsync(fixture.User, HostingLogEvents.IdentityFactorChanged,
            "enabled", "authenticator_enabled", LogLevel.Information, fixture.Http);
        await fixture.Manager.LogIdentityEventAsync(new IdentityUser { Id = "other-user" }, HostingLogEvents.IdentityRevocation,
            "completed", "password_changed", LogLevel.Information, fixture.Http);

        var identifiedLogs = identifiedPrimaryLog.GetLogs();
        identifiedLogs["IdentityAuditUserId"].Should().Be(fixture.User.Id);
        ((List<object>)identifiedLogs["AdditionalEvents"]).Should().Equal(
            new ScopeEvent(HostingLogEvents.IdentityRevocation, "completed", "password_changed"));
        logger.ByEvent(HostingLogEvents.IdentityRevocation)[^1].Property("UserId").Should().Be("other-user");

        var prePopulatedAnonymousLog = new ScopedLog(settings);
        prePopulatedAnonymousLog.WithEvent(new ScopeEvent(
            HostingLogEvents.MfaAuthorizationExemption, "exemption", "mfa_exempt_requirement"));
        fixture.Http.Features.Set<IScopedLog>(prePopulatedAnonymousLog);
        await fixture.Manager.LogSignInFailureAsync(user: null, "TwoFactor", "missing_two_factor_session", fixture.Http);
        fixture.Manager.LogIdentityEvent(principal, HostingLogEvents.IdentityRevocation,
            "forced", "expired_two_factor_sign_out", LogLevel.Warning, fixture.Http);

        prePopulatedAnonymousLog.EventId.Should().Be(HostingLogEvents.MfaAuthorizationExemption.Id);
        prePopulatedAnonymousLog.GetLogs()["IdentityAuditUserId"].Should().Be("user-2");

        var prePopulatedIdentifiedLog = new ScopedLog(settings);
        prePopulatedIdentifiedLog.WithEvent(new ScopeEvent(
            HostingLogEvents.MfaAuthorizationExemption, "exemption", "mfa_exempt_requirement"));
        fixture.Http.Features.Set<IScopedLog>(prePopulatedIdentifiedLog);
        await fixture.Manager.LogIdentityEventAsync(fixture.User, HostingLogEvents.IdentityFactorChanged,
            "enabled", "authenticator_enabled", LogLevel.Information, fixture.Http);
        await fixture.Manager.LogIdentityEventAsync(new IdentityUser { Id = "other-user" }, HostingLogEvents.IdentityRevocation,
            "completed", "password_changed", LogLevel.Information, fixture.Http);

        prePopulatedIdentifiedLog.EventId.Should().Be(HostingLogEvents.MfaAuthorizationExemption.Id);
        prePopulatedIdentifiedLog.GetLogs()["IdentityAuditUserId"].Should().Be(fixture.User.Id);
    }

    [Theory]
    [DataInlineUnit("succeeded", true, "Password", null)]
    [DataInlineUnit("locked-out", true, "Password", null)]
    [DataInlineUnit("two-factor", true, "TwoFactor", "missing_second_factor")]
    [DataInlineUnit("failed", false, "Password", "unknown_account")]
    [DataInlineUnit("failed", false, "TwoFactor", "missing_two_factor_session")]
    [DataInlineUnit("not-allowed", true, "Password", "not_allowed")]
    [DataInlineUnit("failed", true, "Authenticator", "invalid_credentials")]
    public async Task LogSignInResultFailureAsync_Should_Map_Reasons_And_Skip_Succeeded_And_LockedOut(
        string outcome, bool knownUser, string stage, string? expectedReason)
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Warning);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        var result = outcome switch
        {
            "succeeded" => SignInResult.Success,
            "locked-out" => SignInResult.LockedOut,
            "two-factor" => SignInResult.TwoFactorRequired,
            "not-allowed" => SignInResult.NotAllowed,
            _ => SignInResult.Failed
        };

        await fixture.Manager.LogSignInResultFailureAsync(knownUser ? fixture.User : null, stage, result, fixture.Http);

        if (expectedReason == null)
        {
            log.Event.Should().BeNull();
            logger.Entries.Should().BeEmpty();
            return;
        }

        log.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
        log.EventOutcome.Should().Be("failed");
        log.EventReason.Should().Be(expectedReason);
        var entry = logger.ByEvent(HostingLogEvents.IdentitySignInFailed).Should().ContainSingle().Which;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Property("SignInStage").Should().Be(stage);
        entry.Property("EventReason").Should().Be(expectedReason);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task IdentityAuditLogging_Should_Propagate_OperationCanceledException_Only_When_Request_Is_Aborted(bool requestAborted)
    {
        var store = Substitute.For<IUserStore<IdentityUser>>();
        store.GetUserIdAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<string>(new OperationCanceledException()));
        var logger = new RecordingLogger<UserManager<IdentityUser>>();
        using var users = new UserManager<IdentityUser>(store, Options.Create(new IdentityOptions()),
            new PasswordHasher<IdentityUser>(), [], [], new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(), Substitute.For<IServiceProvider>(), logger);
        using var cts = new CancellationTokenSource();
        if (requestAborted) await cts.CancelAsync();
        var http = new DefaultHttpContext { RequestAborted = cts.Token };

        var act = () => users.LogIdentityEventAsync(new IdentityUser { Id = "u1" }, HostingLogEvents.IdentityRecovery,
            "failed", "password_reset_failed", LogLevel.Warning, http);

        if (requestAborted)
        {
            await act.Should().ThrowAsync<OperationCanceledException>();
            return;
        }

        await act.Should().NotThrowAsync();
        logger.ByEvent(HostingLogEvents.IdentityRecovery).Should().ContainSingle()
            .Which.Property("UserId").Should().Be("unavailable");
    }
}
