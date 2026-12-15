using System.Security.Claims;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Extension helpers for partial MFA sign-ins and single-audit forced sign-outs.</summary>
public static class DrnSignInManagerExtensions
{
    private const string ForcedOutcome = "forced";

    /// <summary>Issues a short-lived non-refreshable cookie for mandatory authenticator enrollment.</summary>
    public static Task SignInForMfaSetupAsync<TUser>(this SignInManager<TUser> signInManager, TUser user, TimeProvider timeProvider)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(timeProvider);
        return SignInWithCookieAsync(signInManager, user, timeProvider, MfaClaimValues.MfaSetupRequired);
    }

    /// <summary>Issues a short-lived non-refreshable cookie for a pending two-factor login challenge.</summary>
    public static Task SignInForMfaChallengeAsync<TUser>(this SignInManager<TUser> signInManager, TUser user, TimeProvider timeProvider)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(timeProvider);
        return SignInWithCookieAsync(signInManager, user, timeProvider, MfaClaimValues.MfaInProgress);
    }

    private static async Task SignInWithCookieAsync<TUser>(SignInManager<TUser> manager, TUser user,
        TimeProvider clock, string state) where TUser : class
    {
        var scheme = IdentityConstants.ApplicationScheme;
        const string error = "Restricted MFA sign-in requires the local Identity.Application cookie handler.";
        if (manager.AuthenticationScheme != scheme) throw ExceptionFor.Configuration(error);
        var services = IdentityManagerLogging.ResolveHttpContext(manager, null)?.RequestServices;
        if (services?.GetService<IAuthenticationSchemeProvider>() is { } schemes &&
            (await schemes.GetSchemeAsync(scheme) is not { } registration ||
             !typeof(CookieAuthenticationHandler).IsAssignableFrom(registration.HandlerType)))
            throw ExceptionFor.Configuration(error);

        var options = services?.GetService<IOptionsMonitor<CookieAuthenticationOptions>>()?.Get(scheme);
        if (options != null && options.ForwardSignIn != scheme &&
            (options.ForwardSignIn != null || options.ForwardDefaultSelector != null ||
             options.ForwardDefault != null && options.ForwardDefault != scheme))
            throw ExceptionFor.Configuration(error);

        await manager.SignInAsync(user, IdentityMfaPolicy.CreatePartialMfaCookieProperties(clock), state);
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
            await drn.SignOutAsync(user, ForcedOutcome, reason, level, httpContext);
            return;
        }

        var context = httpContext ?? signInManager.Context;
        await IdentityMfaPolicy.SignOutBrowserAsync(context, signInManager);
        await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, ForcedOutcome, reason, level, context);
    }

    /// <summary>Signs out the current session and logs a single forced <see cref="HostingLogEvents.IdentityRevocation"/> audit event for a principal.</summary>
    public static async Task SignOutForRevocationAsync<TUser>(this SignInManager<TUser> signInManager, ClaimsPrincipal? principal,
        string reason, LogLevel level = LogLevel.Warning, HttpContext? httpContext = null) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (signInManager is DrnSignInManager<TUser> drn)
        {
            await drn.SignOutAsync(principal, ForcedOutcome, reason, level, httpContext);
            return;
        }

        var context = httpContext ?? signInManager.Context;
        var target = principal ?? context.User;
        await IdentityMfaPolicy.SignOutBrowserAsync(context, signInManager);
        signInManager.LogIdentityEvent(target, HostingLogEvents.IdentityRevocation, ForcedOutcome, reason, level, context);
    }
}
