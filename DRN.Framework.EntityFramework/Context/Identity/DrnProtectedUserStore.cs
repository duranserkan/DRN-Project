using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;

namespace DRN.Framework.EntityFramework.Context.Identity;

public class DrnProtectedUserStore<TUser, TRole, TContext, TKey>(
    TContext context,
    IIdentityMfaSecretProtector protector,
    IdentityErrorDescriber? describer = null)
    : UserStore<TUser, TRole, TContext, TKey>(context, describer)
    where TUser : IdentityUser<TKey>
    where TRole : IdentityRole<TKey>
    where TContext : DbContext
    where TKey : IEquatable<TKey>
{
    private readonly IIdentityMfaSecretProtector _protector = protector ?? throw new ArgumentNullException(nameof(protector));

    public override Task SetAuthenticatorKeyAsync(TUser user, string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(key);

        var userId = DrnProtectedUserStoreHelper.RequireUserId(ConvertIdToString(user.Id));
        return base.SetAuthenticatorKeyAsync(user, _protector.ProtectAuthenticatorKey(userId, key), cancellationToken);
    }

    public override async Task<string?> GetAuthenticatorKeyAsync(TUser user, CancellationToken cancellationToken)
    {
        var value = await base.GetAuthenticatorKeyAsync(user, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(value))
            return value;

        var userId = DrnProtectedUserStoreHelper.RequireUserId(ConvertIdToString(user.Id));
        return _protector.UnprotectAuthenticatorKey(userId, value);
    }

    public override Task ReplaceCodesAsync(TUser user, IEnumerable<string> recoveryCodes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(recoveryCodes);

        var userId = DrnProtectedUserStoreHelper.RequireUserId(ConvertIdToString(user.Id));
        var protectedCodes = _protector.ProtectRecoveryCodes(userId, recoveryCodes, cancellationToken);
        return base.ReplaceCodesAsync(user, protectedCodes, cancellationToken);
    }

    public override Task<bool> RedeemCodeAsync(TUser user, string code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(code);

        return DrnProtectedUserStoreHelper.RedeemCodeAsync(
            _protector,
            ConvertIdToString(user.Id),
            code,
            () => GetTokenAsync(user, DrnProtectedUserStoreHelper.InternalLoginProvider, DrnProtectedUserStoreHelper.RecoveryCodesTokenName, cancellationToken),
            codes => base.ReplaceCodesAsync(user, codes, cancellationToken),
            cancellationToken);
    }
}

public class DrnProtectedUserOnlyStore<TUser, TContext, TKey>(
    TContext context,
    IIdentityMfaSecretProtector protector,
    IdentityErrorDescriber? describer = null)
    : UserOnlyStore<TUser, TContext, TKey>(context, describer)
    where TUser : IdentityUser<TKey>
    where TContext : DbContext
    where TKey : IEquatable<TKey>
{
    private readonly IIdentityMfaSecretProtector _protector = protector ?? throw new ArgumentNullException(nameof(protector));

    public override Task SetAuthenticatorKeyAsync(TUser user, string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(key);

        var userId = DrnProtectedUserStoreHelper.RequireUserId(ConvertIdToString(user.Id));
        return base.SetAuthenticatorKeyAsync(user, _protector.ProtectAuthenticatorKey(userId, key), cancellationToken);
    }

    public override async Task<string?> GetAuthenticatorKeyAsync(TUser user, CancellationToken cancellationToken)
    {
        var value = await base.GetAuthenticatorKeyAsync(user, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(value))
            return value;

        var userId = DrnProtectedUserStoreHelper.RequireUserId(ConvertIdToString(user.Id));
        return _protector.UnprotectAuthenticatorKey(userId, value);
    }

    public override Task ReplaceCodesAsync(TUser user, IEnumerable<string> recoveryCodes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(recoveryCodes);

        var userId = DrnProtectedUserStoreHelper.RequireUserId(ConvertIdToString(user.Id));
        var protectedCodes = _protector.ProtectRecoveryCodes(userId, recoveryCodes, cancellationToken);
        return base.ReplaceCodesAsync(user, protectedCodes, cancellationToken);
    }

    public override Task<bool> RedeemCodeAsync(TUser user, string code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(code);

        return DrnProtectedUserStoreHelper.RedeemCodeAsync(
            _protector,
            ConvertIdToString(user.Id),
            code,
            () => GetTokenAsync(user, DrnProtectedUserStoreHelper.InternalLoginProvider, DrnProtectedUserStoreHelper.RecoveryCodesTokenName, cancellationToken),
            codes => base.ReplaceCodesAsync(user, codes, cancellationToken),
            cancellationToken);
    }
}

internal static class DrnProtectedUserStoreHelper
{
    internal const string InternalLoginProvider = "[AspNetUserStore]";
    internal const string RecoveryCodesTokenName = "RecoveryCodes";
    private const int MaxRecoveryCodeLength = 64;

    internal static string RequireUserId(string? userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return userId;
    }

    internal static async Task<bool> RedeemCodeAsync(
        IIdentityMfaSecretProtector protector,
        string? rawUserId,
        string code,
        Func<Task<string?>> getStoredCodesAsync,
        Func<IEnumerable<string>, Task> replaceRawCodesAsync,
        CancellationToken cancellationToken)
    {
        if (code.Length == 0 || code.Length > MaxRecoveryCodeLength)
            return false;

        var stored = await getStoredCodesAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(stored))
            return false;

        var entries = stored.Split(';');
        var hasProtected = false;
        var hasLegacy = false;
        foreach (var entry in entries)
        {
            if (protector.IsProtectedRecoveryCode(entry))
                hasProtected = true;
            else if (entry.Length > 0)
                hasLegacy = true;
        }

        var userId = RequireUserId(rawUserId);
        var match = hasProtected
            ? protector.FindMatchingRecoveryCodeIndex(userId, entries, code, cancellationToken)
            : -1;
        if (match < 0 && hasLegacy)
        {
            for (var i = 0; i < entries.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!protector.IsProtectedRecoveryCode(entries[i]) &&
                    string.Equals(entries[i], code, StringComparison.Ordinal))
                {
                    match = i;
                    break;
                }
            }
        }

        if (match < 0)
            return false;

        List<string> updated = [with(entries.Length - 1)];
        List<string>? legacyRemaining = null;
        for (var i = 0; i < entries.Length; i++)
        {
            if (i == match)
                continue;

            var entry = entries[i];
            if (protector.IsProtectedRecoveryCode(entry))
                updated.Add(entry);
            else if (entry.Length > 0)
            {
                legacyRemaining ??= [];
                legacyRemaining.Add(entry);
            }
        }

        if (legacyRemaining != null)
            updated.AddRange(protector.ProtectRecoveryCodes(userId, legacyRemaining, cancellationToken));

        await replaceRawCodesAsync(updated).ConfigureAwait(false);
        return true;
    }
}
