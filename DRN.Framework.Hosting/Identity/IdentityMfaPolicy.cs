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
    public Task HandleAsync(AuthorizationHandlerContext context)
    {
        if (MfaPrincipal.IsRestricted(context.User) && !context.Requirements.Any(r => r is PendingMfaRequirement))
            context.Fail();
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
    private const string CompositeScheme = "Identity.BearerAndApplication";

    internal static readonly Uri TotpBaseUri = new UriBuilder("otpauth", "totp").Uri;

    internal static string NormalizeAuthenticatorCode(string code) => code.Replace(" ", string.Empty).Replace("-", string.Empty);

    internal static async Task SignOutBrowserAsync<TUser>(HttpContext http, SignInManager<TUser> manager) where TUser : class
    {
        var options = http.RequestServices?.GetService<IOptionsMonitor<CookieAuthenticationOptions>>()?.Get(IdentityConstants.ApplicationScheme);
        if (options?.ForwardSignOut == null && options?.ForwardDefault == null && options?.ForwardDefaultSelector == null &&
            manager.AuthenticationScheme == IdentityConstants.ApplicationScheme)
        {
            await manager.SignOutAsync();
            if (manager is not DrnSignInManager<TUser>) DrnSignInManager<TUser>.ClearPrincipal(http);
            return;
        }

        // Forced revocation targets the local ticket even when an ordinary logout is forwarded.
        ArgumentNullException.ThrowIfNull(http.RequestServices);
        await IdentityApplicationCookieEvents.SignOutApplicationLocallyAsync(http);
        DrnSignInManager<TUser>.ClearPrincipal(http);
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

    internal static async Task<(string[]? Codes, int Count)> IssueRecoveryCodesAsync<TUser>(HttpContext http,
        SignInManager<TUser> manager, TUser user, bool regenerate) where TUser : class
    {
        if (!regenerate)
        {
            try
            {
                var count = await manager.UserManager.CountRecoveryCodesAsync(user);
                if (count != 0) return (null, count);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Enrollment is committed. Never replace codes when the store cannot confirm that none remain.
                await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed",
                    "recovery_codes_count_failed", LogLevel.Warning, http);
                return (null, 0);
            }
        }

        var codes = await GenerateRecoveryCodesAsync(http, manager, user, regenerate);
        return (codes, codes?.Length ?? 0);
    }

    private static async Task<string[]?> GenerateRecoveryCodesAsync<TUser>(HttpContext http,
        SignInManager<TUser> manager, TUser user, bool regenerate) where TUser : class
    {
        string[]? codes = null;
        try
        {
            codes = (await manager.UserManager.GenerateNewTwoFactorRecoveryCodesAsync(user, 10))?.ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A committed enrollment still succeeds. An explicit replacement must report failure.
        }
        finally
        {
            if (codes is not { Length: > 0 } && http.RequestServices.GetService<IUserStore<TUser>>() is IStagedIdentityStore<TUser> store)
                store.DiscardChanges(user);
        }
        if (codes is { Length: > 0 })
        {
            await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "generated",
                regenerate ? "recovery_codes_regenerated" : "recovery_codes_generated", LogLevel.Information, http);
            return codes;
        }
        await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed",
            "recovery_codes_generation_failed", LogLevel.Warning, http);
        return null;
    }

    /// <param name="services">The services containing ASP.NET Core Identity authentication.</param>
    /// <param name="identityApiScheme">The cookie/bearer composite registered by AddIdentityApiEndpoints, or an application-owned equivalent.</param>
    public static IServiceCollection AddDrnIdentityMfaPolicies(this IServiceCollection services, string identityApiScheme = CompositeScheme)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identityApiScheme);
        ApplicationCookieStampValidator.Register(services);
        services.TryAddSingleton(AuthenticationClaimConfig.Default);
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
            .PostConfigure(options => IdentityApplicationCookieEvents.Wrap(options).EnforceFixedMfaDeadline = true)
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
                    MfaPrincipal.HasState(context.User, MfaClaimValues.MfaInProgress) &&
                    !MfaPrincipal.HasState(context.User, MfaClaimValues.MfaSetupRequired)));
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
        if (!MfaPrincipal.HasSingleAccount(principal, claims, requireSubject: true))
            return null;

        // Identity uses the first native claim, even on an unauthenticated identity. External principals may supply only an alias.
        var subject = SubjectClaims.Find(principal.Identities.First(identity => identity.IsAuthenticated), claims);
        if (subject == null) return null;
        var selected = principal.FindFirst(claims.Subject.Type) ?? principal.FindFirst(subject.Type);
        return SameAccount(subject, selected) ? subject : null;
    }

    internal static bool SameAccount(Claim? subject, Claim? other) =>
        subject != null && other != null && subject.Value == other.Value && subject.Issuer == other.Issuer;

    internal static async Task<bool> UsesBearerAsync(HttpContext http)
    {
        if (!http.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return false;

        var selected = http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Ticket?.AuthenticationScheme;
        if (selected == IdentityConstants.ApplicationScheme) return false;
        if (await http.AuthenticateAsync(IdentityConstants.BearerScheme) is not
            { Succeeded: true, Principal: { } bearer, Ticket: { } ticket } ||
            (ticket.AuthenticationScheme != IdentityConstants.BearerScheme &&
             ticket.AuthenticationScheme != $"{IdentityConstants.BearerScheme}:AccessToken"))
            return false;

        var claims = http.RequestServices.GetRequiredService<AuthenticationClaimConfig>();
        var subject = AccountSubject(bearer, claims);
        var account = AccountSubject(http.User, claims);
        if (!SameAccount(subject, account)) return false;

        return selected == ticket.AuthenticationScheme || selected == IdentityConstants.BearerScheme || selected == CompositeScheme ||
               bearer.Identities.Any(identity => identity.IsAuthenticated && http.User.Identities.Contains(identity));
    }

    /// <summary>Use after enrollment authorization for a disabled factor. Retains the original cookie deadline and evidence.</summary>
    public static async Task<(IdentityResult Result, string? Key)> GetOrCreateAuthenticatorKeyAsync<TUser>(
        HttpContext http, SignInManager<TUser> manager, TUser user)
        where TUser : class
    {
        var users = manager.UserManager;
        if (await users.GetTwoFactorEnabledAsync(user))
            return (IdentityResult.Failed(users.ErrorDescriber.InvalidToken()), null);
        var key = await users.GetAuthenticatorKeyAsync(user);
        if (!string.IsNullOrEmpty(key)) return (IdentityResult.Success, key);

        var reset = await InitializeAuthenticatorAsync(http, manager, user);
        if (!reset.Succeeded) return (reset, null);
        await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged,
            "generated", "shared_key_generated", LogLevel.Information, http);
        key = await users.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
            throw new NotSupportedException("The user manager must produce an authenticator key after reset.");
        return (reset, key);
    }

    private static async Task<IdentityResult> InitializeAuthenticatorAsync<TUser>(HttpContext http, SignInManager<TUser> manager, TUser user)
        where TUser : class
    {
        var users = manager.UserManager;
        var cookie = users.SupportsUserSecurityStamp && !await UsesBearerAsync(http)
            ? await http.AuthenticateAsync(IdentityConstants.ApplicationScheme) : null;
        var claims = http.RequestServices.GetRequiredService<AuthenticationClaimConfig>();
        if (cookie is { Succeeded: true, Principal: { } principal })
        {
            var account = AccountSubject(http.User, claims);
            var subject = AccountSubject(principal, claims);
            if (!SameAccount(subject, account) || subject?.Value != await users.GetUserIdAsync(user) ||
                await manager.ValidateSecurityStampAsync(principal) == null)
                return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());

            // Check the factory's account before rotating the key and security stamp.
            var candidate = await TryCreateEnrollmentPrincipalAsync(manager, user);
            if (candidate == null || !SameAccount(subject, AccountSubject(candidate, claims)))
                return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());
        }

        var reset = await ResetMissingKeyAsync(http, users, user);
        if (!reset.Succeeded || cookie is not { Succeeded: true, Principal: { } original }) return reset;
        // Rebuild with the new stamp before reissuing the verified enrollment cookie.
        var replacement = await TryCreateEnrollmentPrincipalAsync(manager, user);
        if (replacement == null || !MfaClaimPreservation.Preserve(original, replacement, claims))
            return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());
        await http.SignInAsync(IdentityConstants.ApplicationScheme, replacement, cookie.Properties);
        return reset;
    }

    private static async Task<ClaimsPrincipal?> TryCreateEnrollmentPrincipalAsync<TUser>(SignInManager<TUser> manager, TUser user)
        where TUser : class
    {
        try
        {
            return await manager.CreateUserPrincipalAsync(user);
        }
        catch (InvalidIdentityPrincipalException)
        {
            return null;
        }
    }

    private static async Task<IdentityResult> ResetMissingKeyAsync<TUser>(HttpContext http, UserManager<TUser> users, TUser user)
        where TUser : class
    {
        IdentityResult? result = null;
        try
        {
            result = await users.ResetAuthenticatorKeyAsync(user);
            return result;
        }
        finally
        {
            if (result?.Succeeded != true && http.RequestServices.GetService<IUserStore<TUser>>() is IStagedIdentityStore<TUser> store)
                store.DiscardChanges(user);
        }
    }

    /// <summary>Must be checked against the final authorized user before reading or modifying factor data.</summary>
    public static bool CanManage(ClaimsPrincipal user, bool factorEnabled, bool mfaEnforced, AuthenticationClaimConfig config)
    {
        if (AccountSubject(user, config) == null || MfaPrincipal.HasState(user, MfaClaimValues.MfaInProgress))
            return false;
        if (MfaPrincipal.IsCompleted(user, config))
            return true;
        return !factorEnabled && (!mfaEnforced || MfaPrincipal.HasState(user, MfaClaimValues.MfaSetupRequired));
    }
}
