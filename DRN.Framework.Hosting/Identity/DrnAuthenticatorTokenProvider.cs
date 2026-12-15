using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity;

internal sealed class DrnAuthenticatorTokenProvider<TUser>(IUserStore<TUser> store, TimeProvider clock)
    : AuthenticatorTokenProvider<TUser> where TUser : class
{
    internal static bool IsConfigured(IdentityOptions options) =>
        options.Tokens.ProviderMap.TryGetValue(options.Tokens.AuthenticatorTokenProvider, out var descriptor) &&
        descriptor.ProviderInstance == null && descriptor.ProviderType == typeof(DrnAuthenticatorTokenProvider<TUser>);

    internal static Task<SignInResult> SignInAsync(SignInManager<TUser> manager, string code, bool persistent, bool rememberClient) =>
        manager is DrnSignInManager<TUser> || IsConfigured(manager.UserManager.Options)
            ? manager.TwoFactorAuthenticatorSignInAsync(code, persistent, rememberClient)
            : Task.FromResult(SignInResult.Failed);

    internal bool UsesStore(IIdentityAttemptStore<TUser> attempts) => ReferenceEquals(store, attempts);

    public override async Task<bool> ValidateAsync(string purpose, string token, UserManager<TUser> manager, TUser user)
    {
        var owner = manager.ServiceProvider.GetService<IUserStore<TUser>>() as IIdentityAttemptStore<TUser>;
        if (owner == null || !UsesStore(owner) || !manager.SupportsUserLockout)
        {
            // Identity charges a failed guess for false. An unavailable nested verifier must abort its owner.
            if (owner?.IsAttemptActive == true || store is IIdentityAttemptStore<TUser> { IsAttemptActive: true })
                throw ExceptionFor.Configuration("Authenticator verification requires the same scoped attempt store.");
            return false;
        }

        // Identity accounts for failed sign-ins. A direct UserManager verification has no such caller.
        var standalone = !owner.IsAttemptActive;
        var unavailable = false;
        bool verified;

        try
        {
            verified = await owner.ExecuteAttemptAsync(user, async () =>
            {
                if (await manager.GetLockoutEnabledAsync(user))
                    return await VerifyAsync(manager, user, token, standalone);
                if (!standalone)
                    throw new InvalidOperationException("Authenticator verification requires account lockout.");

                // A read-only rejection can finish normally and keep the caller's account tracked.
                unavailable = true;
                return false;
            }, CancellationToken.None);
        }
        // Let the owner roll back a failed nested save. It must not count an outage as a guess.
        catch (Exception ex) when (standalone && ex is not OperationCanceledException)
        {
            unavailable = true;
            verified = false;
        }

        if (unavailable)
            await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged, "failed",
                "authenticator_verification_unavailable", LogLevel.Warning);
        else if (standalone && !verified)
            await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentitySignInFailed, "failed",
                "authenticator_verification_rejected", LogLevel.Warning);
        return verified;
    }

    private async Task<bool> VerifyAsync(UserManager<TUser> manager, TUser user, string token, bool standalone)
    {
        if (await manager.IsLockedOutAsync(user)) return false;
        if (await ConsumeAsync(manager, user, token)) return true;
        if (standalone && !(await manager.AccessFailedAsync(user)).Succeeded)
            throw new InvalidOperationException("Unable to persist the Identity attempt.");
        return false;
    }

    private async Task<bool> ConsumeAsync(UserManager<TUser> manager, TUser user, string token)
    {
        // All callers, including direct UserManager verification, accept one optional separator.
        if (string.IsNullOrEmpty(token)) return false;
        var code = token;
        if (token.Length == TotpUtils.DefaultDigits + 1)
        {
            var separator = token.AsSpan().IndexOfAny(' ', '-');
            if (separator >= 0) code = token.Remove(separator, 1);
        }
        if (!TotpUtils.IsValidCode(code)) return false;

        var key = await manager.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key)) return false;

        var previous = await manager.GetAuthenticationTokenAsync(user, AuthenticatorReplay.Provider, AuthenticatorReplay.Name);
        var next = AuthenticatorReplay.Consume(key, code, clock.GetUtcNow(), previous);
        if (next == null) return false;

        var result = await manager.SetAuthenticationTokenAsync(user, AuthenticatorReplay.Provider, AuthenticatorReplay.Name, next);
        if (!result.Succeeded)
            throw new InvalidOperationException("Unable to persist the authenticator verification.");
        return true;
    }
}
