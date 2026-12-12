using System.Runtime.CompilerServices;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.DrnProgram.Configurators;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Logging;
using NetEscapades.AspNetCore.SecurityHeaders.Headers;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Auth;

public class MfaAuthorizationTests
{
    [Fact]
    public void IsMfaEnforced_Should_Require_MfaRequirement_In_Default_Policy()
    {
        var withoutMfa = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()
        };
        var withMfa = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
        };

        MfaAuthorization.IsMfaEnforced(withoutMfa).Should().BeFalse();
        MfaAuthorization.IsMfaEnforced(withMfa).Should().BeTrue();
        new MfaRequirement().Should().Be(new MfaRequirement());
        new MfaRequirement().GetHashCode().Should().Be(new MfaRequirement().GetHashCode());
    }

    [Theory]
    [DataInlineUnit(null, false)]
    [DataInlineUnit(null, true)]
    [DataInlineUnit("", true)]
    [DataInlineUnit("   ", true)]
    [DataInlineUnit("CustomApiKey", false)]
    public void Exemption_Should_Require_Both_Scheme_And_Principal(string? scheme, bool hasPrincipal)
    {
        var options = new MfaExemptionOptions();
        options.MapFromConfig(new MfaExemptionConfig { ExemptAuthSchemes = ["CustomApiKey"] });
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("scope", "api")], "CustomApiKey"));

        MfaAuthorization.IsMfaSatisfied(principal, AuthenticationClaimConfig.Default, options, scheme,
            hasPrincipal ? principal : null).Should().BeFalse();
    }

    [Fact]
    public void AuthAuditLogging_LogEvent_Should_Handle_Custom_Subject_Conflicting_Accounts_And_Explicit_Subject()
    {
        var logger = new RecordingLogger();
        var claimConfig = new AuthenticationClaimConfig { Subject = new("uid") };
        using var settings = SettingsProvider.Development();

        var singleLog = new ScopedLog(settings);
        var singleHttp = new DefaultHttpContext();
        singleHttp.Features.Set<IScopedLog>(singleLog);
        var singlePrincipal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("uid", "ext-user")], "oidc"));

        AuthAuditLogging.LogEvent(logger, singlePrincipal, claimConfig,
            new ScopeEvent(HostingLogEvents.IdentityFactorChanged, "completed", "oidc_stepup"), LogLevel.Information, singleHttp);

        logger.Entries.Should().ContainSingle().Which.Fields["UserId"].Should().Be("ext-user");
        singleLog.EventId.Should().Be(HostingLogEvents.IdentityFactorChanged.Id);
        singleLog.EventReason.Should().Be("oidc_stepup");
        singleLog.GetLogs()["IdentityAuditUserId"].Should().Be("ext-user");

        var conflictLog = new ScopedLog(settings);
        var conflictHttp = new DefaultHttpContext();
        conflictHttp.Features.Set<IScopedLog>(conflictLog);
        var conflictingPrincipal = new ClaimsPrincipal([
            new ClaimsIdentity([new Claim("uid", "u1")], "oidc"),
            new ClaimsIdentity([new Claim("uid", "u2")], "secondary")
        ]);

        AuthAuditLogging.LogEvent(logger, conflictingPrincipal, claimConfig,
            new ScopeEvent(HostingLogEvents.IdentityRevocation, "rejected", "conflict"), LogLevel.Warning, conflictHttp);

        logger.Entries[1].Fields["UserId"].Should().Be("unknown");
        conflictLog.GetLogs().Should().NotContainKey("IdentityAuditUserId");

        var blankSubjectLog = new ScopedLog(settings);
        var blankHttp = new DefaultHttpContext();
        blankHttp.Features.Set<IScopedLog>(blankSubjectLog);
        AuthAuditLogging.LogEvent(logger, "   ", HostingLogEvents.IdentityRecovery, "completed", "explicit", httpContext: blankHttp);
        logger.Entries[2].Fields["UserId"].Should().Be("unknown");
        blankSubjectLog.GetLogs().Should().NotContainKey("IdentityAuditUserId");

        var explicitLog = new ScopedLog(settings);
        var explicitHttp = new DefaultHttpContext();
        explicitHttp.Features.Set<IScopedLog>(explicitLog);
        AuthAuditLogging.LogEvent(logger, "ext-explicit", HostingLogEvents.IdentityRecovery, "completed", "explicit", httpContext: explicitHttp);
        logger.Entries[3].Fields["UserId"].Should().Be("ext-explicit");
        explicitLog.GetLogs()["IdentityAuditUserId"].Should().Be("ext-explicit");
    }

    [Fact]
    public void AuthAuditLogging_LogSignInFailure_Should_Record_Stage_And_Attempt_Count()
    {
        var logger = new RecordingLogger();
        var claimConfig = new AuthenticationClaimConfig { Subject = new("uid") };
        using var settings = SettingsProvider.Development();

        var principalLog = new ScopedLog(settings);
        var principalHttp = new DefaultHttpContext();
        principalHttp.Features.Set<IScopedLog>(principalLog);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("uid", "ext-user")], "oidc"));

        AuthAuditLogging.LogSignInFailure(logger, principal, claimConfig, "Oidc", "invalid_credentials", 3, principalHttp);

        var first = logger.Entries.Should().ContainSingle().Which;
        first.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed);
        first.Level.Should().Be(LogLevel.Warning);
        first.Fields["UserId"].Should().Be("ext-user");
        first.Fields["SignInStage"].Should().Be("Oidc");
        first.Fields["AccessFailedCount"].Should().Be(3);
        var principalLogs = principalLog.GetLogs();
        principalLogs["IdentityAuditUserId"].Should().Be("ext-user");
        principalLogs["IdentitySignInFailureStage"].Should().Be("Oidc");
        principalLogs["IdentityAccessFailedCount"].Should().Be(3);

        var subjectLog = new ScopedLog(settings);
        var subjectHttp = new DefaultHttpContext();
        subjectHttp.Features.Set<IScopedLog>(subjectLog);
        AuthAuditLogging.LogSignInFailure(logger, "ext-2", "Authenticator", "locked_out", 0, subjectHttp);

        var second = logger.Entries[1];
        second.Fields["UserId"].Should().Be("ext-2");
        second.Fields["SignInStage"].Should().Be("Authenticator");
        second.Fields["AccessFailedCount"].Should().Be(0);
        var subjectLogs = subjectLog.GetLogs();
        subjectLogs["IdentityAuditUserId"].Should().Be("ext-2");
        subjectLogs["IdentitySignInFailureStage"].Should().Be("Authenticator");
        subjectLogs.Should().NotContainKey("IdentityAccessFailedCount");
    }

    [Fact]
    public void NoReferrerAttribute_And_IdentityReferrerPolicy_Should_Emit_NoReferrer_For_Marked_And_Rejected_Query_Endpoints()
    {
        var usage = typeof(NoReferrerAttribute).GetCustomAttribute<AttributeUsageAttribute>();
        usage.Should().NotBeNull();
        usage!.ValidOn.Should().Be(AttributeTargets.Class | AttributeTargets.Method);
        usage.Inherited.Should().BeTrue();
        typeof(NoReferrerAttribute).Should().BeAssignableTo<INoReferrerMetadata>();

        using var settings = SettingsProvider.Development();
        var policies = new HeaderPolicyCollection();
        DrnSecurityConfigurator.ConfigureDefaultSecurityHeaders(policies, settings, _ => { });
        var referrerPolicy = policies["Referrer-Policy"].Should().BeAssignableTo<ReferrerPolicyHeader>().Which;

        var standardContext = new DefaultHttpContext();
        standardContext.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/normal"), 0,
            EndpointMetadataCollection.Empty, "Normal"));
        GetReferrerPolicyValue(referrerPolicy, standardContext).Should().Be("strict-origin-when-cross-origin");

        var markedContext = new DefaultHttpContext();
        markedContext.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/callback"), 0,
            new EndpointMetadataCollection(new NoReferrerAttribute()), "Callback"));
        GetReferrerPolicyValue(referrerPolicy, markedContext).Should().Be("no-referrer");

        var rejectedQueryContext = new DefaultHttpContext();
        rejectedQueryContext.Request.QueryString = new QueryString("?code=secret");
        rejectedQueryContext.SetEndpoint(new Endpoint(_ => Task.CompletedTask, EndpointMetadataCollection.Empty, "MethodNotAllowed"));
        GetReferrerPolicyValue(referrerPolicy, rejectedQueryContext).Should().Be("no-referrer");
    }

    [Fact]
    public void AuthAuditLogging_Should_Attach_UserId_On_First_NonEmpty_Event_Without_Overwriting()
    {
        var logger = new RecordingLogger();
        using var settings = SettingsProvider.Development();
        var scopedLog = new ScopedLog(settings);
        var http = new DefaultHttpContext();
        http.Features.Set<IScopedLog>(scopedLog);

        AuthAuditLogging.LogSignInFailure(logger, (string?)null, "TwoFactor", "missing_two_factor_session", 0, http);
        scopedLog.GetLogs().Should().NotContainKey("IdentityAuditUserId");

        AuthAuditLogging.LogEvent(logger, "u-first", HostingLogEvents.IdentityRevocation, "forced", "expired_two_factor_sign_out",
            LogLevel.Warning, http);
        scopedLog.GetLogs()["IdentityAuditUserId"].Should().Be("u-first");

        AuthAuditLogging.LogEvent(logger, "u-second", HostingLogEvents.IdentityRecovery, "completed", "later_event",
            LogLevel.Information, http);
        scopedLog.GetLogs()["IdentityAuditUserId"].Should().Be("u-first");
        scopedLog.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
        scopedLog.GetLogs()["IdentitySignInFailureStage"].Should().Be("TwoFactor");
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public void AuthAuditLogging_Should_Retry_Only_When_The_Failed_UserId_Write_Stored_Nothing(bool storedBeforeFailure)
    {
        const string key = "IdentityAuditUserId";
        var scopedLog = Substitute.For<IScopedLog>();
        var http = new DefaultHttpContext();
        http.Features.Set(scopedLog);
        Dictionary<string, object> fields = [];
        scopedLog.GetLogs().Returns(fields);
        scopedLog.Add(key, Arg.Any<string>()).Returns(call =>
        {
            var subject = call.ArgAt<string>(1);
            if (subject != "first" || storedBeforeFailure)
                fields[key] = subject;
            if (subject == "first")
                throw new InvalidOperationException("Scope write failed.");
            return scopedLog;
        });

        DRN.Framework.Hosting.Auth.AuthAuditLogging.LogSignInFailure(null, "first", "Password", "failed", httpContext: http);
        DRN.Framework.Hosting.Auth.AuthAuditLogging.LogSignInFailure(null, "second", "Password", "failed", httpContext: http);

        fields[key].Should().Be(storedBeforeFailure ? "first" : "second");
        scopedLog.Received(1).Add("IdentityAuditCaptureUnavailable", true);
    }

    [Fact]
    public void AuthAuditLogging_Should_Attach_Failure_Details_Only_To_The_First_Registered_Event()
    {
        var scopedLog = Substitute.For<IScopedLog>();
        var http = new DefaultHttpContext();
        http.Features.Set(scopedLog);
        ScopeEvent? primary = null;
        scopedLog.Event.Returns(_ => primary);
        var firstCall = true;
        scopedLog.WithEvent(Arg.Any<ScopeEvent>()).Returns(call =>
        {
            if (firstCall)
            {
                firstCall = false;
                DRN.Framework.Hosting.Auth.AuthAuditLogging.LogSignInFailure(null, null, "Authenticator", "failed", 2, http);
            }
            primary ??= call.Arg<ScopeEvent>();
            return scopedLog;
        });

        DRN.Framework.Hosting.Auth.AuthAuditLogging.LogSignInFailure(null, null, "Password", "failed", 1, http);

        scopedLog.Received(1).Add("IdentitySignInFailureStage", "Authenticator");
        scopedLog.Received(1).Add("IdentityAccessFailedCount", 2);
        scopedLog.DidNotReceive().Add("IdentitySignInFailureStage", "Password");
        scopedLog.DidNotReceive().Add("IdentityAccessFailedCount", 1);
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public void AuthAuditLogging_Should_Record_CaptureUnavailable_Without_Throwing_When_ScopedLog_Fails(bool fallbackAlsoThrows)
    {
        var logger = new RecordingLogger();
        var scopedLog = Substitute.For<IScopedLog>();
        scopedLog.TraceId.Returns("0123456789abcdef0123456789abcdef");
        scopedLog.CorrelationId.Returns("corr-1");
        scopedLog.WithEvent(Arg.Any<ScopeEvent>()).Returns(_ => throw new InvalidOperationException("Scope write failed."));
        if (fallbackAlsoThrows)
        {
            scopedLog.Add("IdentityAuditCaptureUnavailable", true).Returns(_ => throw new InvalidOperationException("Marker failed."));
            scopedLog.When(x => x.AddWarning(Arg.Any<string>(), null)).Do(_ => throw new InvalidOperationException("Warning failed."));
        }

        var http = new DefaultHttpContext();
        http.Features.Set(scopedLog);

        var act = () => AuthAuditLogging.LogEvent(logger, "u-1", HostingLogEvents.IdentityRevocation, "forced", "revoked",
            LogLevel.Warning, http);

        act.Should().NotThrow();
        scopedLog.Received(1).Add("IdentityAuditCaptureUnavailable", true);
        scopedLog.Received(1).AddWarning(Arg.Is<string>(message => message.Contains("audit capture")), null);
        var entry = logger.Entries.Should().ContainSingle().Which;
        entry.EventId.Should().Be(HostingLogEvents.IdentityRevocation);
        entry.Fields["UserId"].Should().Be("u-1");
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetValue")]
    private static extern string GetReferrerPolicyValue(ReferrerPolicyHeader header, HttpContext context);

    private sealed class RecordingLogger : ILogger
    {
        internal List<(LogLevel Level, EventId EventId, Dictionary<string, object?> Fields)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, eventId, ((IEnumerable<KeyValuePair<string, object?>>)state!).ToDictionary(pair => pair.Key, pair => pair.Value)));
    }
}
