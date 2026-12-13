using System.Security.Claims;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Logging;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using static DRN.Framework.Hosting.Identity.IdentityMfaPolicy;

namespace DRN.Framework.Hosting.Identity;

internal static class IdentityAuthenticatorSetup
{
    internal const string ProvisioningUnavailable = "AuthenticatorProvisioningUnavailable";
    internal static readonly Uri TotpBaseUri = new UriBuilder("otpauth", "totp").Uri;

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
        AuthenticationTicket? renewal = null;
        var generated = false;
        async Task<(IdentityResult Result, string? Key)> ProvisionAsync()
        {
            var outcome = await ProvisionKeyAsync(http, manager, user, store, nested, issuingBearer);
            generated = outcome.Generated;
            renewal = outcome.Renewal;
            return (outcome.Result, outcome.Key);
        }

        (IdentityResult Result, string? Key) provision;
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

        if (generated)
            await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged,
                "generated", "shared_key_generated", LogLevel.Information, http);
        if (renewal != null)
            await http.SignInAsync(renewal.AuthenticationScheme, renewal.Principal, renewal.Properties);
        return provision;
    }

    private static async Task<(IdentityResult Result, string? Key, bool Generated, AuthenticationTicket? Renewal)> ProvisionKeyAsync<TUser>(
        HttpContext http, SignInManager<TUser> manager, TUser user, IIdentityAttemptStore<TUser>? store, bool nested, bool issuingBearer)
        where TUser : class
    {
        var users = manager.UserManager;
        // Recheck enrollment under the account lock before exposing the key.
        if (await users.GetTwoFactorEnabledAsync(user))
            return (IdentityResult.Failed(users.ErrorDescriber.InvalidToken()), null, false, null);
        var key = await users.GetAuthenticatorKeyAsync(user);
        if (!string.IsNullOrEmpty(key)) return (IdentityResult.Success, key, false, null);
        // Only the transaction owner can publish a replacement cookie.
        if (nested) throw new InvalidOperationException("Cannot provision an authenticator during another attempt.");

        var reset = await InitializeAuthenticatorAsync(http, manager, user, issuingBearer);
        if (!reset.Result.Succeeded)
        {
            if (store != null) throw new FactorWriteException(reset.Result);
            return (reset.Result, null, false, null);
        }
        key = await users.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
            throw new NotSupportedException("The user manager must produce an authenticator key after reset.");
        return (reset.Result, key, true, reset.Renewal);
    }

    private static IdentityResult Unavailable() => IdentityResult.Failed(new IdentityError
    {
        Code = ProvisioningUnavailable, Description = "Authenticator setup is unavailable. Please try again later."
    });

    private static async Task<(IdentityResult Result, AuthenticationTicket? Renewal)> InitializeAuthenticatorAsync<TUser>(
        HttpContext http, SignInManager<TUser> manager, TUser user, bool issuingBearer)
        where TUser : class
    {
        var users = manager.UserManager;
        var cookie = !issuingBearer && users.SupportsUserSecurityStamp && !await UsesBearerAsync(http)
            ? await http.AuthenticateAsync(IdentityConstants.ApplicationScheme) : null;
        var claims = http.RequestServices.GetRequiredService<AuthenticationClaimConfig>();
        if (cookie is { Succeeded: true, Principal: { } principal })
        {
            var account = AccountSubject(http.User, claims);
            var subject = AccountSubject(principal, claims);
            if (!SameAccount(subject, account) || subject?.Value != await users.GetUserIdAsync(user) ||
                await manager.ValidateSecurityStampAsync(principal) == null)
                return (IdentityResult.Failed(users.ErrorDescriber.InvalidToken()), null);

            // Check the factory's account before rotating the key and security stamp.
            var candidate = await TryCreateEnrollmentPrincipalAsync(manager, user);
            if (candidate == null || !SameAccount(subject, AccountSubject(candidate, claims)))
                return (IdentityResult.Failed(users.ErrorDescriber.InvalidToken()), null);
        }

        var reset = await ResetMissingKeyAsync(http, users, user);
        if (!reset.Succeeded)
        {
            var invalid = reset.Errors.Any(error => error.Code == users.ErrorDescriber.InvalidToken().Code);
            return (invalid ? reset : Unavailable(), null);
        }
        if (cookie is not { Succeeded: true, Principal: { } original }) return (reset, null);
        // Prepare the ticket under the lock, but publish it only after the stamp commits.
        var renewal = await CreateRenewalAsync(manager, user, original, cookie.Properties, claims);
        return renewal == null ? (IdentityResult.Failed(users.ErrorDescriber.InvalidToken()), null) : (reset, renewal);
    }

    internal static async Task<AuthenticationTicket?> CreateRenewalAsync<TUser>(SignInManager<TUser> manager,
        TUser user, ClaimsPrincipal original, AuthenticationProperties? properties, AuthenticationClaimConfig claims) where TUser : class
    {
        var replacement = await TryCreateEnrollmentPrincipalAsync(manager, user);
        if (replacement == null || !SameAccount(AccountSubject(original, claims), AccountSubject(replacement, claims)) ||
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
}
