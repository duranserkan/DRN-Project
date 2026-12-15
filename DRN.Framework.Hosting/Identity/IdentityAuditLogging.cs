using System.Security.Claims;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Logging;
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
        return LogUserEventAsync(signInManager.UserManager, signInManager.Logger, user, new ScopeEvent(eventId, outcome, reason), level, context);
    }

    /// <summary>Logs a correlated identity audit event without credentials or PII.</summary>
    public static Task LogIdentityEventAsync<TUser>(this UserManager<TUser> userManager, TUser? user,
        EventId eventId, string outcome, string reason, LogLevel level = LogLevel.Information, HttpContext? httpContext = null) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(userManager);
        return LogUserEventAsync(userManager, userManager.Logger, user, new ScopeEvent(eventId, outcome, reason), level, httpContext);
    }

    /// <summary>Logs a correlated identity audit event for an authenticated principal without reloading the user.</summary>
    public static void LogIdentityEvent<TUser>(this SignInManager<TUser> signInManager, ClaimsPrincipal? principal,
        EventId eventId, string outcome, string reason, LogLevel level = LogLevel.Information, HttpContext? httpContext = null) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        var context = ResolveHttpContext(signInManager, httpContext);
        string? userId = null;
        var lookupFailed = false;
        if (principal != null)
        {
            try
            {
                var subject = IdentityMfaPolicy.AccountSubject(principal, AuditClaims(signInManager, context));
                if (subject != null && signInManager.UserManager.GetUserId(principal) == subject.Value)
                    userId = subject.Value;
            }
            catch (OperationCanceledException) when (IsRequestAborted(context))
            {
                throw;
            }
            catch (Exception)
            {
                lookupFailed = true;
            }
        }
        AuthAuditLogging.EmitAuditEvent(signInManager.Logger, userId, new ScopeEvent(eventId, outcome, reason), level,
            AuthAuditLogging.TryGetScopedLog(context), userIdUnavailable: lookupFailed);
    }

    private static AuthenticationClaimConfig AuditClaims<TUser>(SignInManager<TUser> manager, HttpContext? context) where TUser : class
    {
        if (manager is DrnSignInManager<TUser> drn) return drn.ClaimConfig;
        if (context?.RequestServices?.GetService<AuthenticationClaimConfig>() is { } configured) return configured;

        // Standalone Identity can select a native claim type without registering DRN mappings.
        var type = manager.UserManager.Options.ClaimsIdentity.UserIdClaimType;
        return type == ClaimTypes.NameIdentifier
            ? AuthenticationClaimConfig.Default
            : AuthenticationClaimConfig.Default with { Subject = new(type) };
    }

    /// <summary>Logs a correlated sign-in failure warning with user ID, stage, reason, and attempt count without credentials or PII.</summary>
    public static async Task LogSignInFailureAsync<TUser>(this SignInManager<TUser> signInManager, TUser? user,
        string stage, string reason, HttpContext? httpContext = null) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        var context = ResolveHttpContext(signInManager, httpContext);
        int? failedAttempts = 0;
        if (user != null && signInManager.UserManager.SupportsUserLockout)
        {
            var lookup = await TryLookupAsync(() => signInManager.UserManager.GetAccessFailedCountAsync(user), context);
            failedAttempts = lookup.Failed ? null : lookup.Value;
        }
        await signInManager.LogSignInFailureWithCountAsync(user, stage, reason, failedAttempts, context);
    }

    internal static Task LogSignInFailureWithCountAsync<TUser>(this SignInManager<TUser> signInManager, TUser? user,
        string stage, string reason, int? failedAttempts, HttpContext? httpContext = null) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        var context = ResolveHttpContext(signInManager, httpContext);
        return LogUserEventAsync(signInManager.UserManager, signInManager.Logger, user,
            new ScopeEvent(HostingLogEvents.IdentitySignInFailed, "failed", reason), LogLevel.Warning, context, (stage, failedAttempts));
    }

    /// <summary>Maps an unsuccessful <see cref="SignInResult"/> to a correlated sign-in failure audit event, skipping succeeded and locked-out results.</summary>
    public static Task LogSignInResultFailureAsync<TUser>(this SignInManager<TUser> signInManager, TUser? user,
        string stage, SignInResult result, HttpContext? httpContext = null) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        ArgumentNullException.ThrowIfNull(result);
        if (result.Succeeded || result.IsLockedOut)
            return Task.CompletedTask;
        if (result is UnavailableSignInResult)
            return signInManager.LogSignInFailureWithCountAsync(user, stage, "verification_unavailable", null, httpContext);

        var reason = result switch
        {
            { RequiresTwoFactor: true } => "missing_second_factor",
            _ when user == null && stage == IdentityLoginDefaults.PrimaryFactorStage => "unknown_account",
            _ when user == null => "missing_two_factor_session",
            { IsNotAllowed: true } => "not_allowed",
            _ => "invalid_credentials"
        };
        return signInManager.LogSignInFailureAsync(user, stage, reason, httpContext);
    }

    private static async Task LogUserEventAsync<TUser>(UserManager<TUser> userManager, ILogger? logger, TUser? user,
        ScopeEvent scopeEvent, LogLevel level, HttpContext? httpContext,
        (string Stage, int? Attempts)? failure = null) where TUser : class
    {
        var lookup = user == null ? default : await TryLookupAsync(() => userManager.GetUserIdAsync(user), httpContext);
        AuthAuditLogging.EmitAuditEvent(logger, AuthAuditLogging.NormalizeUserId(lookup.Value), scopeEvent, level,
            AuthAuditLogging.TryGetScopedLog(httpContext), failure, lookup.Failed);
    }

    private static bool IsRequestAborted(HttpContext? httpContext) => httpContext?.RequestAborted.IsCancellationRequested == true;

    private static async Task<(T? Value, bool Failed)> TryLookupAsync<T>(Func<Task<T>> lookup, HttpContext? httpContext)
    {
        try
        {
            return (await lookup(), false);
        }
        catch (OperationCanceledException) when (IsRequestAborted(httpContext))
        {
            throw;
        }
        catch (Exception)
        {
            return (default, true);
        }
    }

    internal static HttpContext? ResolveHttpContext<TUser>(SignInManager<TUser> signInManager, HttpContext? httpContext) where TUser : class
    {
        if (httpContext != null)
            return httpContext;
        try { return signInManager.Context; }
        catch (InvalidOperationException) { return null; }
    }
}
