using System.Security.Claims;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Logging;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity;

public static partial class IdentityManagerLogging
{
    /// <summary>Logs a correlated identity audit event without credentials or PII.</summary>
    public static Task LogIdentityEventAsync<TUser>(this SignInManager<TUser> signInManager, TUser? user,
        EventId eventId, string outcome, string reason, LogLevel level = LogLevel.Information, HttpContext? httpContext = null) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        var context = ResolveHttpContext(signInManager, httpContext);
        return LogUserEventAsync(signInManager.UserManager, signInManager.Logger, user, eventId, outcome, reason, level, context);
    }

    /// <summary>Logs a correlated identity audit event without credentials or PII.</summary>
    public static Task LogIdentityEventAsync<TUser>(this UserManager<TUser> userManager, TUser? user,
        EventId eventId, string outcome, string reason, LogLevel level = LogLevel.Information, HttpContext? httpContext = null) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(userManager);
        return LogUserEventAsync(userManager, userManager.Logger, user, eventId, outcome, reason, level, httpContext);
    }

    /// <summary>Logs a correlated identity audit event for an authenticated principal without reloading the user.</summary>
    public static void LogIdentityEvent<TUser>(this SignInManager<TUser> signInManager, ClaimsPrincipal? principal,
        EventId eventId, string outcome, string reason, LogLevel level = LogLevel.Information, HttpContext? httpContext = null) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        var context = ResolveHttpContext(signInManager, httpContext);
        string? userId = null;
        if (principal != null)
        {
            try
            {
                userId = AuthAuditLogging.NormalizeUserId(signInManager.UserManager.GetUserId(principal));
            }
            catch (OperationCanceledException) when (IsRequestAborted(context))
            {
                throw;
            }
            catch (Exception)
            {
                // Optional lookup must not interrupt authentication or revocation handling.
            }
        }
        AuthAuditLogging.EmitAuditEvent(signInManager.Logger, userId, eventId, outcome, reason, level, AuthAuditLogging.TryGetScopedLog(context));
    }

    /// <summary>Logs a correlated sign-in failure warning with user ID, stage, reason, and attempt count without credentials or PII.</summary>
    public static async Task LogSignInFailureAsync<TUser>(this SignInManager<TUser> signInManager, TUser? user,
        string stage, string reason, HttpContext? httpContext = null) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        var context = ResolveHttpContext(signInManager, httpContext);
        var userId = user == null ? null : AuthAuditLogging.NormalizeUserId(await TryLookupAsync(() => signInManager.UserManager.GetUserIdAsync(user), context));
        var failedAttempts = user == null || !signInManager.UserManager.SupportsUserLockout
            ? 0
            : await TryLookupAsync(() => signInManager.UserManager.GetAccessFailedCountAsync(user), context);
        AuthAuditLogging.EmitAuditEvent(signInManager.Logger, userId, HostingLogEvents.IdentitySignInFailed, "failed", reason,
            LogLevel.Warning, AuthAuditLogging.TryGetScopedLog(context), stage, failedAttempts);
    }

    internal static async Task LogSignInFailureWithCountAsync<TUser>(this SignInManager<TUser> signInManager, TUser? user,
        string stage, string reason, int failedAttempts, HttpContext? httpContext = null) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        var context = ResolveHttpContext(signInManager, httpContext);
        var userId = user == null ? null : AuthAuditLogging.NormalizeUserId(await TryLookupAsync(() => signInManager.UserManager.GetUserIdAsync(user), context));
        AuthAuditLogging.EmitAuditEvent(signInManager.Logger, userId, HostingLogEvents.IdentitySignInFailed, "failed", reason,
            LogLevel.Warning, AuthAuditLogging.TryGetScopedLog(context), stage, failedAttempts);
    }

    /// <summary>Maps an unsuccessful <see cref="SignInResult"/> to a correlated sign-in failure audit event, skipping succeeded and locked-out results.</summary>
    public static Task LogSignInResultFailureAsync<TUser>(this SignInManager<TUser> signInManager, TUser? user,
        string stage, SignInResult result, HttpContext? httpContext = null) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        ArgumentNullException.ThrowIfNull(result);
        if (result.Succeeded || result.IsLockedOut)
            return Task.CompletedTask;

        var reason = result.RequiresTwoFactor
            ? "missing_second_factor"
            : user == null
                ? stage == "Password" ? "unknown_account" : "missing_two_factor_session"
                : result.IsNotAllowed
                    ? "not_allowed"
                    : "invalid_credentials";
        return signInManager.LogSignInFailureAsync(user, stage, reason, httpContext);
    }

    private static async Task LogUserEventAsync<TUser>(UserManager<TUser> userManager, ILogger? logger, TUser? user,
        EventId eventId, string outcome, string reason, LogLevel level, HttpContext? httpContext) where TUser : class
    {
        var userId = user == null ? null : AuthAuditLogging.NormalizeUserId(await TryLookupAsync(() => userManager.GetUserIdAsync(user), httpContext));
        AuthAuditLogging.EmitAuditEvent(logger, userId, eventId, outcome, reason, level, AuthAuditLogging.TryGetScopedLog(httpContext));
    }

    private static bool IsRequestAborted(HttpContext? httpContext) => httpContext?.RequestAborted.IsCancellationRequested == true;

    private static async Task<T?> TryLookupAsync<T>(Func<Task<T>> lookup, HttpContext? httpContext)
    {
        try
        {
            return await lookup();
        }
        catch (OperationCanceledException) when (IsRequestAborted(httpContext))
        {
            throw;
        }
        catch (Exception)
        {
            return default;
        }
    }

    private static HttpContext? ResolveHttpContext<TUser>(SignInManager<TUser> signInManager, HttpContext? httpContext) where TUser : class
    {
        if (httpContext != null)
            return httpContext;
        try { return signInManager.Context; }
        catch (InvalidOperationException) { return null; }
    }
}
