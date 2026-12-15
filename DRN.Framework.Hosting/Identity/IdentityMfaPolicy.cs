using System.Security.Claims;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal sealed class PendingMfaRequirement : MfaExemptRequirement
{
    internal static PendingMfaRequirement Instance { get; } = new();

    private PendingMfaRequirement() { }
}

internal sealed class PendingMfaHandler : IAuthorizationHandler
{
    internal static bool Denies(ClaimsPrincipal user, IEnumerable<IAuthorizationRequirement> requirements) =>
        MfaPrincipal.IsRestricted(user) && !requirements.Contains(PendingMfaRequirement.Instance);

    public Task HandleAsync(AuthorizationHandlerContext context)
    {
        if (Denies(context.User, context.Requirements)) context.Fail();
        return Task.CompletedTask;
    }
}

/// <summary>Opt-in policies for local ASP.NET Core Identity enrollment and challenge endpoints.</summary>
public static class IdentityMfaPolicy
{
    // TODO(MFA-05): Add passkey registration/authentication and recovery integration; grant
    // assurance only after verifying user verification, and prevent weaker fallback from bypassing policy.
    public const string Enrollment = "IdentityMfaEnrollment";
    public const string BrowserEnrollment = "IdentityBrowserMfaEnrollment";
    public const string Challenge = "IdentityMfaChallenge";
    public static readonly TimeSpan PartialMfaLifetime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan DefaultMaxSessionLifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan MaxAllowedSessionLifetime = TimeSpan.FromDays(365);
    private const string CompositeScheme = "Identity.BearerAndApplication";

    /// <summary>Creates non-refreshable short-lived cookie properties for pending MFA setup or challenge sessions.</summary>
    public static AuthenticationProperties CreatePartialMfaCookieProperties(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return new AuthenticationProperties
        {
            AllowRefresh = false,
            ExpiresUtc = timeProvider.GetUtcNow().Add(PartialMfaLifetime),
            IsPersistent = false
        };
    }

    internal static async Task<bool> HasSchemeAsync(HttpContext httpContext, string scheme)
    {
        var schemes = httpContext.RequestServices?.GetService<IAuthenticationSchemeProvider>();
        return schemes == null || await schemes.GetSchemeAsync(scheme) != null;
    }

    internal static async Task<AuthenticateResult?> TryAuthenticateApplicationCookieAsync(HttpContext httpContext)
    {
        var authService = httpContext.RequestServices?.GetService<IAuthenticationService>();
        if (authService == null || !await HasSchemeAsync(httpContext, IdentityConstants.ApplicationScheme))
            return null;

        return await authService.AuthenticateAsync(httpContext, IdentityConstants.ApplicationScheme);
    }

    internal static async Task SignOutBrowserAsync<TUser>(HttpContext httpContext, SignInManager<TUser> signInManager,
        TUser user, string reason, LogLevel level = LogLevel.Warning) where TUser : class
    {
        await SignOutBrowserAsync(httpContext, signInManager);
        await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "forced", reason, level, httpContext);
    }

    internal static async Task SignOutBrowserAsync<TUser>(HttpContext http, SignInManager<TUser> manager) where TUser : class
    {
        if (manager is DrnSignInManager<TUser> drn)
        {
            await drn.SignOutWithoutAuditAsync(http);
            return;
        }

        var managerContext = IdentityManagerLogging.ResolveHttpContext(manager, null) ?? http;
        if (RequiresLocalSignOut(managerContext, manager.AuthenticationScheme))
            await SignOutCookiesLocallyAsync(managerContext);
        else
            await manager.SignOutAsync();
        DrnSignInManager<TUser>.ClearPrincipal(http);
        if (!ReferenceEquals(managerContext, http)) DrnSignInManager<TUser>.ClearPrincipal(managerContext);
    }

    internal static bool RequiresLocalSignOut(HttpContext http, string scheme)
    {
        var options = http.RequestServices?.GetService<IOptionsMonitor<CookieAuthenticationOptions>>()?.Get(IdentityConstants.ApplicationScheme);
        return scheme != IdentityConstants.ApplicationScheme || options?.ForwardSignOut != null ||
               options?.ForwardDefault != null || options?.ForwardDefaultSelector != null;
    }

    internal static async Task SignOutCookiesLocallyAsync(HttpContext http)
    {
        // Forced revocation targets the local ticket even when an ordinary logout is forwarded.
        ArgumentNullException.ThrowIfNull(http.RequestServices);
        await IdentityApplicationCookieEvents.SignOutApplicationLocallyAsync(http);
        var schemes = http.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>();
        if (await schemes.GetSchemeAsync(IdentityConstants.ExternalScheme) != null)
            await http.SignOutAsync(IdentityConstants.ExternalScheme);
        if (await schemes.GetSchemeAsync(IdentityConstants.TwoFactorUserIdScheme) != null)
            await http.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
    }

    internal static async Task<TUser?> GetAccountAsync<TUser>(UserManager<TUser> users, ClaimsPrincipal principal,
        AuthenticationClaimConfig claims) where TUser : class
    {
        var subject = AccountSubject(principal, claims);
        if (subject == null || await users.GetUserAsync(principal) is not { } user) return null;
        return await users.GetUserIdAsync(user) == subject.Value ? user : null;
    }

    /// <param name="services">The services containing ASP.NET Core Identity authentication.</param>
    /// <param name="identityApiScheme">The cookie/bearer composite registered by AddIdentityApiEndpoints, or an application-owned equivalent.</param>
    public static IServiceCollection AddDrnIdentityMfaPolicies(this IServiceCollection services, string identityApiScheme = CompositeScheme) =>
        services.AddDrnIdentityMfaPolicies(DefaultMaxSessionLifetime, identityApiScheme);

    /// <summary>Registers local Identity MFA policies and enforces an absolute application-cookie session lifetime cap.</summary>
    /// <param name="services">The services containing ASP.NET Core Identity authentication.</param>
    /// <param name="maxSessionLifetime">Maximum absolute lifetime for Identity.Application sessions, including sliding renewal (one second to 365 days).</param>
    /// <param name="identityApiScheme">The cookie/bearer composite registered by AddIdentityApiEndpoints, or an application-owned equivalent.</param>
    public static IServiceCollection AddDrnIdentityMfaPolicies(this IServiceCollection services, TimeSpan maxSessionLifetime,
        string identityApiScheme = CompositeScheme)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(identityApiScheme);
        if (maxSessionLifetime < TimeSpan.FromSeconds(1) || maxSessionLifetime > MaxAllowedSessionLifetime)
            throw new ArgumentOutOfRangeException(nameof(maxSessionLifetime), maxSessionLifetime,
                "The maximum session lifetime must be at least one second and at most 365 days.");

        ApplicationCookieStampValidator.Register(services);
        services.TryAddSingleton(AuthenticationClaimConfig.Default);
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
            .PostConfigure(options =>
            {
                var events = IdentityApplicationCookieEvents.Wrap(options);
                events.EnforceFixedMfaDeadline = true;
                events.MaxSessionLifetime = maxSessionLifetime;
                IdentityApplicationCookieHandler.LimitRenewalCookies(options);
            })
            .Validate(options => options.EventsType == null && options.Events is IdentityApplicationCookieEvents { EnforceFixedMfaDeadline: true },
                "Fixed MFA expiry requires its application cookie events. Set host events with ConfigureApplicationCookie.")
            .ValidateOnStart();
        services.AddAuthorization();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationHandler, MfaExemptHandler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationHandler, PendingMfaHandler>());
        services.AddOptions<AuthorizationOptions>().Configure<AuthenticationClaimConfig>((options, claims) =>
        {
            options.AddPolicy(Enrollment, policy => ConfigureEnrollment(policy, identityApiScheme, claims));
            options.AddPolicy(BrowserEnrollment, policy => ConfigureEnrollment(policy, IdentityConstants.ApplicationScheme, claims));
            options.AddPolicy(Challenge, policy => policy
                .AddAuthenticationSchemes(IdentityConstants.ApplicationScheme)
                .AddRequirements(PendingMfaRequirement.Instance)
                .RequireAssertion(context => AccountSubject(context.User, claims) != null &&
                    MfaPrincipal.PendingState(context.User) is { Challenge: true, Setup: false }));
        });
        return services;
    }

    private static void ConfigureEnrollment(AuthorizationPolicyBuilder policy, string scheme, AuthenticationClaimConfig claims) => policy
        .AddAuthenticationSchemes(scheme)
        .AddRequirements(PendingMfaRequirement.Instance)
        .RequireAssertion(context => AccountSubject(context.User, claims) != null &&
            !MfaPrincipal.HasState(context.User, MfaClaimValues.MfaInProgress));

    internal static Claim? AccountSubject(ClaimsPrincipal principal, AuthenticationClaimConfig claims)
    {
        // Identity uses the first native claim, even on an unauthenticated identity. External principals may supply only an alias.
        var subject = MfaPrincipal.AccountSubject(principal, claims);
        if (subject == null) return null;
        var selected = principal.FindFirst(claims.Subject.Type) ?? principal.FindFirst(subject.Type);
        return SubjectClaims.SameAccount(subject, selected) ? subject : null;
    }

    internal static async Task<bool> UsesBearerAsync(HttpContext http)
    {
        if (!http.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return false;

        var selected = http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Ticket?.AuthenticationScheme;
        if (selected == IdentityConstants.ApplicationScheme || http.RequestServices?.GetService<IAuthenticationService>() == null ||
            !await HasSchemeAsync(http, IdentityConstants.BearerScheme)) return false;
        var ticket = (await http.AuthenticateAsync(IdentityConstants.BearerScheme)).Ticket;
        if (ticket == null || (ticket.AuthenticationScheme != IdentityConstants.BearerScheme &&
                               ticket.AuthenticationScheme != $"{IdentityConstants.BearerScheme}:AccessToken"))
            return false;

        var bearer = ticket.Principal;
        var claims = http.RequestServices.GetRequiredService<AuthenticationClaimConfig>();
        var subject = AccountSubject(bearer, claims);
        var account = AccountSubject(http.User, claims);
        if (!SubjectClaims.SameAccount(subject, account)) return false;

        return selected == ticket.AuthenticationScheme || selected == IdentityConstants.BearerScheme || selected == CompositeScheme ||
               bearer.Identities.Any(identity => identity.IsAuthenticated && http.User.Identities.Contains(identity));
    }

    /// <summary>Use after enrollment authorization for a disabled factor. Retains the original cookie deadline and evidence.</summary>
    public static Task<(IdentityResult Result, string? Key)> GetOrCreateAuthenticatorKeyAsync<TUser>(
        HttpContext http, SignInManager<TUser> manager, TUser user) where TUser : class =>
        IdentityAuthenticatorSetup.GetOrCreateKeyAsync(http, manager, user);

    /// <summary>Must be checked against the final authorized user before reading or modifying factor data.</summary>
    public static bool CanManage(ClaimsPrincipal user, bool factorEnabled, bool mfaEnforced, AuthenticationClaimConfig config)
    {
        if (AccountSubject(user, config) == null) return false;
        var pending = MfaPrincipal.PendingState(user);
        if (pending.Challenge) return false;
        if (pending.Setup) return !factorEnabled;
        return (!factorEnabled && !mfaEnforced) || MfaPrincipal.HasCompletionMarker(user, config.Mfa);
    }
}
