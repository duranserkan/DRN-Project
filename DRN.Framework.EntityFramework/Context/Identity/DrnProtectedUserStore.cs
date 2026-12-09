using System.Security.Cryptography;
using System.Text;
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
    where TContext : DbContext, IDrnContextIdentity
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
    where TContext : DbContext, IDrnContextIdentity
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
    private const int MaxRecoveryCodeUtf8Bytes = (MaxRecoveryCodeLength + 1) * 3;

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
        var isProtected = new bool[entries.Length];
        var hasProtected = false;
        var hasLegacy = false;
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (protector.IsProtectedRecoveryCode(entry))
            {
                isProtected[i] = true;
                hasProtected = true;
            }
            else if (entry.Length > 0)
            {
                hasLegacy = true;
            }
        }

        var userId = RequireUserId(rawUserId);
        var matched = new bool[entries.Length];
        var anyMatch = false;
        if (hasProtected)
        {
            var offset = 0;
            while (offset < entries.Length)
            {
                var relativeMatch = protector.FindMatchingRecoveryCodeIndex(
                    userId,
                    entries.AsSpan(offset),
                    code,
                    cancellationToken);
                if (relativeMatch < 0)
                    break;

                var index = offset + relativeMatch;
                matched[index] = true;
                anyMatch = true;
                offset = index + 1;
            }
        }

        if (hasLegacy)
            anyMatch |= MarkMatchingLegacyEntries(entries, isProtected, matched, code, cancellationToken);

        if (!anyMatch)
            return false;

        List<string> updated = [with(entries.Length - 1)];
        List<string>? legacyRemaining = null;
        for (var i = 0; i < entries.Length; i++)
        {
            if (matched[i])
                continue;

            var entry = entries[i];
            if (isProtected[i] || entry.Length > MaxRecoveryCodeLength)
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

    private static bool MarkMatchingLegacyEntries(
        string[] entries,
        bool[] isProtected,
        bool[] matched,
        string code,
        CancellationToken cancellationToken)
    {
        Span<byte> codeUtf8 = stackalloc byte[Encoding.UTF8.GetByteCount(code)];
        Span<byte> entryUtf8 = stackalloc byte[MaxRecoveryCodeUtf8Bytes];
        try
        {
            Encoding.UTF8.GetBytes(code, codeUtf8);
            var matchedAny = false;
            for (var i = 0; i < entries.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = entries[i];
                if (isProtected[i] || entry.Length == 0 || entry.Length > MaxRecoveryCodeLength)
                    continue;

                var entryByteCount = Encoding.UTF8.GetBytes(entry, entryUtf8);
                if (CryptographicOperations.FixedTimeEquals(entryUtf8[..entryByteCount], codeUtf8))
                {
                    matched[i] = true;
                    matchedAny = true;
                }
            }

            return matchedAny;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(entryUtf8);
            CryptographicOperations.ZeroMemory(codeUtf8);
        }
    }
}
