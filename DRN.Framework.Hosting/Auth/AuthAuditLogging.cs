using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Scope;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Auth;

/// <summary>Provider-neutral correlated authentication and MFA audit logging for ASP.NET Identity and external IdPs.</summary>
public static class AuthAuditLogging
{
    private static readonly ConditionalWeakTable<IScopedLog, AuditScopeState> ScopeStates = [];

    private sealed class AuditScopeState
    {
        private int _userIdRecorded;

        internal void RecordUserId(IScopedLog scopedLog, string userId)
        {
            const string key = "IdentityAuditUserId";
            if (Interlocked.CompareExchange(ref _userIdRecorded, 1, 0) != 0)
                return;

            try
            {
                scopedLog.Add(key, userId);
            }
            catch (Exception)
            {
                // A sink can throw after storing the first subject. Retry only a confirmed missing write.
                if (!scopedLog.GetLogs().ContainsKey(key))
                    Volatile.Write(ref _userIdRecorded, 0);
                throw;
            }
        }
    }

    /// <summary>Logs a correlated auth audit event for a principal using <see cref="AuthenticationClaimConfig"/> without credentials or PII.</summary>
    public static void LogEvent(ILogger? logger, ClaimsPrincipal? principal, AuthenticationClaimConfig? claimConfig,
        EventId eventId, string outcome, string reason, LogLevel level = LogLevel.Information, HttpContext? httpContext = null) =>
        EmitAuditEvent(logger, ExtractSubject(principal, claimConfig), eventId, outcome, reason, level, TryGetScopedLog(httpContext));

    /// <summary>Logs a correlated auth audit event with an explicit subject identifier without credentials or PII.</summary>
    public static void LogEvent(ILogger? logger, string? subjectId, EventId eventId, string outcome, string reason,
        LogLevel level = LogLevel.Information, HttpContext? httpContext = null) =>
        EmitAuditEvent(logger, NormalizeUserId(subjectId), eventId, outcome, reason, level, TryGetScopedLog(httpContext));

    /// <summary>Logs a correlated sign-in failure warning with subject, stage, reason, and attempt count without credentials or PII.</summary>
    public static void LogSignInFailure(ILogger? logger, string? subjectId, string stage, string reason,
        int failedAttempts = 0, HttpContext? httpContext = null) =>
        EmitAuditEvent(logger, NormalizeUserId(subjectId), HostingLogEvents.IdentitySignInFailed, "failed", reason,
            LogLevel.Warning, TryGetScopedLog(httpContext), stage, failedAttempts);

    /// <summary>Logs a correlated sign-in failure warning for a principal using <see cref="AuthenticationClaimConfig"/>.</summary>
    public static void LogSignInFailure(ILogger? logger, ClaimsPrincipal? principal, AuthenticationClaimConfig? claimConfig,
        string stage, string reason, int failedAttempts = 0, HttpContext? httpContext = null) =>
        LogSignInFailure(logger, ExtractSubject(principal, claimConfig), stage, reason, failedAttempts, httpContext);

    internal static void EmitAuditEvent(ILogger? logger, string? userId, EventId eventId,
        string outcome, string reason, LogLevel level, IScopedLog? scopedLog, string? stage = null, int failedAttempts = 0)
    {
        string? traceId;
        string? correlationId = null;
        if (scopedLog == null)
        {
            traceId = GetCurrentW3CTraceId();
        }
        else
        {
            try
            {
                traceId = scopedLog.TraceId;
                correlationId = scopedLog.CorrelationId;
            }
            catch (Exception)
            {
                traceId = GetCurrentW3CTraceId();
            }

            try
            {
                var scopeEvent = new ScopeEvent(eventId, outcome, reason);
                scopedLog.WithEvent(scopeEvent);
                if (!string.IsNullOrEmpty(userId))
                    ScopeStates.GetValue(scopedLog, static _ => new AuditScopeState()).RecordUserId(scopedLog, userId);
                if (stage != null && ReferenceEquals(scopedLog.Event, scopeEvent))
                {
                    scopedLog.Add("IdentitySignInFailureStage", stage);
                    if (failedAttempts > 0)
                        scopedLog.Add("IdentityAccessFailedCount", failedAttempts);
                }
            }
            catch (Exception)
            {
                // An optional diagnostic sink must not interrupt authentication, recovery, or revocation handling.
                TryMarkCaptureUnavailable(scopedLog);
            }
        }

        if (logger?.IsEnabled(level) != true)
            return;

        if (stage != null)
            logger.Log(level, eventId,
                "Identity sign-in {EventOutcome} ({EventReason}) for user {UserId} at stage {SignInStage} (FailedAttempts={AccessFailedCount}); trace {TraceId}; correlation {CorrelationId}",
                outcome, reason, userId ?? "unknown", stage, failedAttempts, traceId, correlationId);
        else
            logger.Log(level, eventId,
                "Identity event {EventOutcome} ({EventReason}) for user {UserId}; trace {TraceId}; correlation {CorrelationId}",
                outcome, reason, userId ?? "unknown", traceId, correlationId);
    }

    internal static string? NormalizeUserId(string? userId) => string.IsNullOrWhiteSpace(userId) ? null : userId;

    internal static IScopedLog? TryGetScopedLog(HttpContext? httpContext)
    {
        try
        {
            return httpContext?.Features.Get<IScopedLog>() ?? ScopeContext.Log;
        }
        catch (Exception)
        {
            return ScopeContext.Log;
        }
    }

    private static string? ExtractSubject(ClaimsPrincipal? principal, AuthenticationClaimConfig? claimConfig)
    {
        if (principal == null)
            return null;

        var config = claimConfig ?? AuthenticationClaimConfig.Default;
        if (!MfaPrincipal.HasSingleAccount(principal, config, requireSubject: true))
            return null;

        foreach (var identity in principal.Identities)
        {
            if (!identity.IsAuthenticated)
                continue;
            if (SubjectClaims.Find(identity, config) is { } claim)
                return NormalizeUserId(claim.Value);
        }

        return null;
    }

    private static string? GetCurrentW3CTraceId() =>
        Activity.Current is { IdFormat: ActivityIdFormat.W3C, TraceId: var traceId } && traceId != default
            ? traceId.ToString()
            : null;

    private static void TryMarkCaptureUnavailable(IScopedLog scopedLog)
    {
        try { scopedLog.Add("IdentityAuditCaptureUnavailable", true); }
        catch (Exception) { /* Best-effort diagnostic marker; ignore sink failures. */ }

        try { scopedLog.AddWarning("Authentication audit capture on the request scope failed."); }
        catch (Exception) { /* Best-effort diagnostic warning; ignore sink failures. */ }
    }
}
