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
        ScopeEvent scopeEvent, LogLevel level = LogLevel.Information, HttpContext? httpContext = null) =>
        EmitAuditEvent(logger, ExtractSubject(principal, claimConfig), scopeEvent, level, TryGetScopedLog(httpContext));

    /// <summary>Logs a correlated auth audit event with an explicit subject identifier without credentials or PII.</summary>
    public static void LogEvent(ILogger? logger, string? subjectId, EventId eventId, string outcome, string reason,
        LogLevel level = LogLevel.Information, HttpContext? httpContext = null) =>
        EmitAuditEvent(logger, NormalizeUserId(subjectId), new ScopeEvent(eventId, outcome, reason), level, TryGetScopedLog(httpContext));

    /// <summary>Logs a correlated sign-in failure warning with subject, stage, reason, and attempt count without credentials or PII.</summary>
    public static void LogSignInFailure(ILogger? logger, string? subjectId, string stage, string reason,
        int failedAttempts = 0, HttpContext? httpContext = null) =>
        EmitAuditEvent(logger, NormalizeUserId(subjectId), new ScopeEvent(HostingLogEvents.IdentitySignInFailed, "failed", reason),
            LogLevel.Warning, TryGetScopedLog(httpContext), (stage, failedAttempts));

    /// <summary>Logs a correlated sign-in failure warning for a principal using <see cref="AuthenticationClaimConfig"/>.</summary>
    public static void LogSignInFailure(ILogger? logger, ClaimsPrincipal? principal, AuthenticationClaimConfig? claimConfig,
        string stage, string reason, int failedAttempts = 0, HttpContext? httpContext = null) =>
        LogSignInFailure(logger, ExtractSubject(principal, claimConfig), stage, reason, failedAttempts, httpContext);

    internal static void EmitAuditEvent(ILogger? logger, string? userId, ScopeEvent scopeEvent,
        LogLevel level, IScopedLog? scopedLog, (string Stage, int? Attempts)? failure = null, bool userIdUnavailable = false)
    {
        var captureFailed = userIdUnavailable || failure is { Attempts: null };
        var traceId = GetCurrentW3CTraceId();
        string? correlationId = null;
        if (scopedLog != null)
        {
            try
            {
                traceId = scopedLog.TraceId;
                correlationId = scopedLog.CorrelationId;
            }
            catch (Exception)
            {
                captureFailed = true;
            }

            try
            {
                RecordScope(scopedLog, scopeEvent, userId, failure);
            }
            catch (Exception)
            {
                captureFailed = true;
            }
        }

        try
        {
            if (logger == null || !logger.IsEnabled(level))
                return;

            var (eventId, outcome, reason) = scopeEvent;
            var subject = userIdUnavailable ? "unavailable" : userId ?? "unknown";
            if (failure is { } signIn)
                logger.Log(level, eventId,
                    "Identity sign-in {EventOutcome} ({EventReason}) for user {UserId} at stage {SignInStage} (FailedAttempts={AccessFailedCount}); trace {TraceId}; correlation {CorrelationId}",
                    outcome, reason, subject, signIn.Stage, signIn.Attempts, traceId, correlationId);
            else
                logger.Log(level, eventId,
                    "Identity event {EventOutcome} ({EventReason}) for user {UserId}; trace {TraceId}; correlation {CorrelationId}",
                    outcome, reason, subject, traceId, correlationId);
        }
        catch (Exception)
        {
            captureFailed = true;
        }
        finally
        {
            if (captureFailed && scopedLog != null)
                TryMarkCaptureUnavailable(scopedLog);
        }
    }

    private static void RecordScope(IScopedLog log, ScopeEvent scopeEvent, string? userId, (string Stage, int? Attempts)? failure)
    {
        log.WithEvent(scopeEvent);
        if (!string.IsNullOrEmpty(userId))
            ScopeStates.GetValue(log, static _ => new AuditScopeState()).RecordUserId(log, userId);
        if (failure is not { } signIn || !ReferenceEquals(log.Event, scopeEvent))
            return;

        log.Add("IdentitySignInFailureStage", signIn.Stage);
        if (signIn.Attempts is > 0)
            log.Add("IdentityAccessFailedCount", signIn.Attempts.Value);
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
            return null;
        }
    }

    internal static string? ExtractSubject(ClaimsPrincipal? principal, AuthenticationClaimConfig? claimConfig)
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

    internal static void TryMarkCaptureUnavailable(IScopedLog scopedLog, CancellationToken requestAborted = default)
    {
        try { scopedLog.Add("IdentityAuditCaptureUnavailable", true); }
        catch (OperationCanceledException) when (requestAborted.IsCancellationRequested) { throw; }
        catch (Exception) { /* Best-effort diagnostic marker; ignore sink failures. */ }

        try { scopedLog.AddWarning("Authentication audit capture on the request scope failed."); }
        catch (OperationCanceledException) when (requestAborted.IsCancellationRequested) { throw; }
        catch (Exception) { /* Best-effort diagnostic warning; ignore sink failures. */ }
    }
}
