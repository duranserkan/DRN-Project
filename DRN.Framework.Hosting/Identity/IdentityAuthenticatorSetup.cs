using System.Security.Claims;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth.MFA;
using Flurl;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static DRN.Framework.Hosting.Identity.IdentityMfaPolicy;

namespace DRN.Framework.Hosting.Identity;

internal readonly record struct AuthenticatorProvision(IdentityResult Result)
{
    [Sensitive] internal string? Key { get; init; }
    [Sensitive] internal AuthenticationTicket? Renewal { get; init; }
    internal bool Generated { get; init; }
}

internal readonly record struct CookieRenewalResult(IdentityResult Result, [property: Sensitive] AuthenticationTicket? Renewal = null);

internal static class IdentityAuthenticatorSetup
{
    internal const string ProvisioningUnavailable = "AuthenticatorProvisioningUnavailable";
    internal static readonly Uri TotpBaseUri = new UriBuilder("otpauth", "totp").Uri;

    internal static async Task<string> GenerateQrCodeUriAsync<TUser>(HttpContext http, UserManager<TUser> users, TUser user, string key)
        where TUser : class
    {
        var label = users.SupportsUserEmail ? await users.GetEmailAsync(user) : null;
        if (string.IsNullOrEmpty(label)) label = await users.GetUserNameAsync(user) ?? await users.GetUserIdAsync(user);
        var services = http.RequestServices;
        var issuer = services.GetService<IAppSettings>()?.ApplicationName ?? services.GetRequiredService<IHostEnvironment>().ApplicationName;
        return TotpBaseUri.AppendPathSegment($"{issuer}:{label}")
            .SetQueryParam("secret", key.ToUpperInvariant())
            .SetQueryParam("issuer", issuer)
            .SetQueryParam("digits", TotpUtils.DefaultDigits);
    }

    internal static async Task<(IdentityResult Result, string? Key)> GetOrCreateKeyAsync<TUser>(
        HttpContext http, SignInManager<TUser> manager, TUser user, bool issuingBearer = false)
        where TUser : class
    {
        var users = manager.UserManager;
        var owner = users.ServiceProvider.GetService<IUserStore<TUser>>();
        if (!ReferenceEquals(owner, http.RequestServices.GetService<IUserStore<TUser>>()))
            return (Unavailable(), null);
        var store = owner as IIdentityAttemptStore<TUser>;
        var nested = store?.IsAttemptActive == true;
        Task<AuthenticatorProvision> ProvisionAsync() => ProvisionKeyAsync(http, manager, user, owner, nested, issuingBearer);

        AuthenticatorProvision provision;
        try
        {
            provision = store == null ? await ProvisionAsync()
                : await store.ExecuteAttemptAsync(user, ProvisionAsync, http.RequestAborted);
        }
        catch (FactorWriteException ex) when (!nested)
        {
            return (ex.Failure, null);
        }
        catch (Exception ex) when (!nested && ex is not OperationCanceledException)
        {
            await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged, "failed",
                "authenticator_provisioning_unavailable", LogLevel.Warning, http);
            return (Unavailable(), null);
        }

        if (provision.Generated)
            await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged,
                "generated", "shared_key_generated", LogLevel.Information, http);
        if (provision.Renewal is { } renewal)
            await http.SignInAsync(renewal.AuthenticationScheme, renewal.Principal, renewal.Properties);
        return (provision.Result, provision.Key);
    }

    private static async Task<AuthenticatorProvision> ProvisionKeyAsync<TUser>(
        HttpContext http, SignInManager<TUser> manager, TUser user, IUserStore<TUser>? owner, bool nested, bool issuingBearer)
        where TUser : class
    {
        var users = manager.UserManager;
        // Recheck enrollment under the account lock before exposing the key.
        if (await users.GetTwoFactorEnabledAsync(user))
            return new(IdentityResult.Failed(users.ErrorDescriber.InvalidToken()));
        var key = await users.GetAuthenticatorKeyAsync(user);
        if (!string.IsNullOrEmpty(key)) return new(IdentityResult.Success) { Key = key };
        // Only the transaction owner can publish a replacement cookie.
        if (nested) throw new InvalidOperationException("Cannot provision an authenticator during another attempt.");

        var reset = await InitializeAuthenticatorAsync(http, manager, user, owner as IStagedIdentityStore<TUser>, issuingBearer);
        if (!reset.Result.Succeeded)
        {
            if (owner is IIdentityAttemptStore<TUser>) throw new FactorWriteException(reset.Result);
            return new(reset.Result);
        }
        key = await users.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
            throw new NotSupportedException("The user manager must produce an authenticator key after reset.");
        return new(reset.Result) { Key = key, Generated = true, Renewal = reset.Renewal };
    }

    private static IdentityResult Unavailable() => IdentityResult.Failed(new IdentityError
    {
        Code = ProvisioningUnavailable, Description = "Authenticator setup is unavailable. Please try again later."
    });

    private static async Task<CookieRenewalResult> InitializeAuthenticatorAsync<TUser>(
        HttpContext http, SignInManager<TUser> manager, TUser user, IStagedIdentityStore<TUser>? store, bool issuingBearer)
        where TUser : class
    {
        var users = manager.UserManager;
        if (issuingBearer || !users.SupportsUserSecurityStamp || await UsesBearerAsync(http))
            return new(await ResetKeyAsync(users, user, store));

        var claims = http.RequestServices.GetRequiredService<AuthenticationClaimConfig>();
        var requiresSetupCookie = MfaPrincipal.HasState(http.User, MfaClaimValues.MfaSetupRequired);
        return await ExecuteWithCookieRenewalAsync(http, manager, user, claims, requiresSetupCookie,
            (u, account) => ResetKeyAsync(u, account, store));
    }

    private static async Task<IdentityResult> ResetKeyAsync<TUser>(UserManager<TUser> users, TUser user, IStagedIdentityStore<TUser>? store)
        where TUser : class
    {
        var reset = store == null
            ? await users.ResetAuthenticatorKeyAsync(user)
            : await store.ApplyStagedAsync(user, () => users.ResetAuthenticatorKeyAsync(user));
        if (reset.Succeeded) return reset;

        var invalid = IdentityApiHelper.HasErrorCode(reset, users.ErrorDescriber.InvalidToken().Code);
        return invalid ? reset : Unavailable();
    }

    internal static async Task<CookieRenewalResult> ExecuteWithCookieRenewalAsync<TUser>(
        HttpContext http, SignInManager<TUser> manager, TUser user, AuthenticationClaimConfig claims,
        bool requiresSetupCookie, Func<UserManager<TUser>, TUser, Task<IdentityResult>> mutate)
        where TUser : class
    {
        var users = manager.UserManager;
        var cookie = (await TryAuthenticateApplicationCookieAsync(http))?.Ticket;
        if (cookie == null)
            return requiresSetupCookie
                ? new(IdentityResult.Failed(users.ErrorDescriber.InvalidToken()))
                : new(await mutate(users, user));

        var original = cookie.Principal;
        var accountSubject = AccountSubject(http.User, claims);
        var cookieSubject = AccountSubject(original, claims);
        if (!SubjectClaims.SameAccount(accountSubject, cookieSubject) ||
            cookieSubject?.Value != await users.GetUserIdAsync(user) ||
            MfaPrincipal.PendingState(original) != MfaPrincipal.PendingState(http.User) ||
            await manager.ValidateSecurityStampAsync(original) == null ||
            await CreateRenewalAsync(manager, user, original, cookie.Properties, claims) == null)
            return new(IdentityResult.Failed(users.ErrorDescriber.InvalidToken()));

        var result = await mutate(users, user);
        if (!result.Succeeded) return new(result);

        // Prepare the ticket under the lock, but publish it only after the stamp commits.
        var renewal = await CreateRenewalAsync(manager, user, original, cookie.Properties, claims);
        return renewal == null ? new(IdentityResult.Failed(users.ErrorDescriber.InvalidToken())) : new(result, renewal);
    }

    internal static async Task<AuthenticationTicket?> CreateRenewalAsync<TUser>(SignInManager<TUser> manager,
        TUser user, ClaimsPrincipal original, AuthenticationProperties? properties, AuthenticationClaimConfig claims) where TUser : class
    {
        var replacement = await TryCreateEnrollmentPrincipalAsync(manager, user);
        if (replacement == null || !SubjectClaims.SameAccount(AccountSubject(original, claims), AccountSubject(replacement, claims)) ||
            !MfaClaimPreservation.Preserve(original, replacement, claims))
            return null;
        return new AuthenticationTicket(replacement, properties, IdentityConstants.ApplicationScheme);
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
}
