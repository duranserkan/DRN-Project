using System.Security.Claims;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Extension helpers for partial MFA sign-ins and single-audit forced sign-outs.</summary>
public static class DrnSignInManagerExtensions
{
    /// <summary>Issues a short-lived non-refreshable cookie for mandatory authenticator enrollment.</summary>
    public static Task SignInForMfaSetupAsync<TUser>(this SignInManager<TUser> signInManager, TUser user, TimeProvider timeProvider)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(timeProvider);
        return signInManager.SignInAsync(user, IdentityMfaPolicy.CreatePartialMfaCookieProperties(timeProvider), MfaClaimValues.MfaSetupRequired);
    }

    /// <summary>Issues a short-lived non-refreshable cookie for a pending two-factor login challenge.</summary>
    public static Task SignInForMfaChallengeAsync<TUser>(this SignInManager<TUser> signInManager, TUser user, TimeProvider timeProvider)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(timeProvider);
        return signInManager.SignInAsync(user, IdentityMfaPolicy.CreatePartialMfaCookieProperties(timeProvider), MfaClaimValues.MfaInProgress);
    }

    /// <summary>Signs out the current session and logs a single forced <see cref="HostingLogEvents.IdentityRevocation"/> audit event.</summary>
    public static async Task SignOutForRevocationAsync<TUser>(this SignInManager<TUser> signInManager, TUser user,
        string reason, LogLevel level = LogLevel.Warning, HttpContext? httpContext = null) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (signInManager is DrnSignInManager<TUser> drn)
        {
            await drn.SignOutAsync(user, "forced", reason, level, httpContext);
            return;
        }

        var context = IdentityManagerLogging.ResolveHttpContext(signInManager, httpContext);
        await signInManager.SignOutAsync();
        ClearNonDrnPrincipal(signInManager, context);
        await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "forced", reason, level, context);
    }

    /// <summary>Signs out the current session and logs a single forced <see cref="HostingLogEvents.IdentityRevocation"/> audit event for a principal.</summary>
    public static async Task SignOutForRevocationAsync<TUser>(this SignInManager<TUser> signInManager, ClaimsPrincipal? principal,
        string reason, LogLevel level = LogLevel.Warning, HttpContext? httpContext = null) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (signInManager is DrnSignInManager<TUser> drn)
        {
            await drn.SignOutAsync(principal, "forced", reason, level, httpContext);
            return;
        }

        var context = IdentityManagerLogging.ResolveHttpContext(signInManager, httpContext);
        var target = principal ?? context?.User;
        await signInManager.SignOutAsync();
        ClearNonDrnPrincipal(signInManager, context);
        signInManager.LogIdentityEvent(target, HostingLogEvents.IdentityRevocation, "forced", reason, level, context);
    }

    private static void ClearNonDrnPrincipal<TUser>(SignInManager<TUser> signInManager, HttpContext? context) where TUser : class
    {
        if (context != null)
            DrnSignInManager<TUser>.ClearPrincipal(context);
        if (IdentityManagerLogging.ResolveHttpContext(signInManager, null) is { } managerContext && !ReferenceEquals(managerContext, context))
            DrnSignInManager<TUser>.ClearPrincipal(managerContext);
    }
}
