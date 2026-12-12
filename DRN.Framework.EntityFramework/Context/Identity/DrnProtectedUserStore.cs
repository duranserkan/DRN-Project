using System.Diagnostics.CodeAnalysis;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Npgsql;

namespace DRN.Framework.EntityFramework.Context.Identity;

[SuppressMessage("SonarQube", "S2436",
    Justification = "IdentityBuilder closes the EF UserStore with the user, role, context and key types from the registered Identity model.")]
public class DrnProtectedUserStore<TUser, TRole, TContext, TKey>(
    TContext context,
    IIdentityMfaSecretProtector protector,
    IdentityErrorDescriber? describer = null)
    : UserStore<TUser, TRole, TContext, TKey>(context, describer), IStagedIdentityStore<TUser>
    where TUser : IdentityUser<TKey>
    where TRole : IdentityRole<TKey>
    where TContext : DbContext, IDrnContextIdentity
    where TKey : IEquatable<TKey>
{
    private readonly IIdentityMfaSecretProtector _protector = protector ?? throw new ArgumentNullException(nameof(protector));

    public void DiscardChanges(TUser user) => DrnProtectedUserStoreHelper.DiscardChanges<TKey>(Context, user);

    public override Task<IdentityResult> CreateAsync(TUser user, CancellationToken cancellationToken = default) =>
        DrnProtectedUserStoreHelper.SaveAsync<TKey>(Context, user, ErrorDescriber, () => base.CreateAsync(user, cancellationToken));

    public override Task<IdentityResult> UpdateAsync(TUser user, CancellationToken cancellationToken = default) =>
        DrnProtectedUserStoreHelper.SaveAsync<TKey>(Context, user, ErrorDescriber, () => base.UpdateAsync(user, cancellationToken));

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

    public override async Task<int> CountCodesAsync(TUser user, CancellationToken cancellationToken)
    {
        var stored = await GetTokenAsync(user, DrnProtectedUserStoreHelper.InternalLoginProvider,
            DrnProtectedUserStoreHelper.RecoveryCodesTokenName, cancellationToken).ConfigureAwait(false);
        return DrnProtectedUserStoreHelper.CountCodes(_protector, stored);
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

[SuppressMessage("SonarQube", "S2436",
    Justification = "IdentityBuilder closes the EF UserOnlyStore with the user, context and key types from the registered Identity model.")]
public class DrnProtectedUserOnlyStore<TUser, TContext, TKey>(
    TContext context,
    IIdentityMfaSecretProtector protector,
    IdentityErrorDescriber? describer = null)
    : UserOnlyStore<TUser, TContext, TKey>(context, describer), IStagedIdentityStore<TUser>
    where TUser : IdentityUser<TKey>
    where TContext : DbContext, IDrnContextIdentity
    where TKey : IEquatable<TKey>
{
    private readonly IIdentityMfaSecretProtector _protector = protector ?? throw new ArgumentNullException(nameof(protector));

    public void DiscardChanges(TUser user) => DrnProtectedUserStoreHelper.DiscardChanges<TKey>(Context, user);

    public override Task<IdentityResult> CreateAsync(TUser user, CancellationToken cancellationToken = default) =>
        DrnProtectedUserStoreHelper.SaveAsync<TKey>(Context, user, ErrorDescriber, () => base.CreateAsync(user, cancellationToken));

    public override Task<IdentityResult> UpdateAsync(TUser user, CancellationToken cancellationToken = default) =>
        DrnProtectedUserStoreHelper.SaveAsync<TKey>(Context, user, ErrorDescriber, () => base.UpdateAsync(user, cancellationToken));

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

    public override async Task<int> CountCodesAsync(TUser user, CancellationToken cancellationToken)
    {
        var stored = await GetTokenAsync(user, DrnProtectedUserStoreHelper.InternalLoginProvider,
            DrnProtectedUserStoreHelper.RecoveryCodesTokenName, cancellationToken).ConfigureAwait(false);
        return DrnProtectedUserStoreHelper.CountCodes(_protector, stored);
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

    internal static void DiscardChanges<TKey>(DbContext context, IdentityUser<TKey> user) where TKey : IEquatable<TKey>
    {
        // A validator can fail before UpdateAsync, leaving the user and factor rows tracked for a later save.
        var factors = context.ChangeTracker.Entries<IdentityUserToken<TKey>>()
            .Where(entry => entry.Entity.UserId.Equals(user.Id) && entry.Entity.LoginProvider == InternalLoginProvider &&
                            (entry.Entity.Name is "AuthenticatorKey" or RecoveryCodesTokenName) &&
                            entry.State != EntityState.Unchanged).ToArray();
        foreach (var factor in factors)
            factor.State = EntityState.Detached;

        var account = context.Entry(user);
        if (account.State == EntityState.Modified)
        {
            account.CurrentValues.SetValues(account.OriginalValues);
            account.State = EntityState.Unchanged;
        }
    }

    internal static async Task<IdentityResult> SaveAsync<TKey>(DbContext context, IdentityUser<TKey> user,
        IdentityErrorDescriber errors, Func<Task<IdentityResult>> save) where TKey : IEquatable<TKey>
    {
        try
        {
            return await save().ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
               { SqlState: PostgresErrorCodes.UniqueViolation, TableName: "users", ConstraintName: "EmailIndex" or "UserNameIndex" } conflict)
        {
            context.Entry(user).State = EntityState.Detached;
            return IdentityResult.Failed(conflict.ConstraintName == "EmailIndex"
                ? errors.DuplicateEmail(user.Email!)
                : errors.DuplicateUserName(user.UserName!));
        }
    }

    internal static int CountCodes(IIdentityMfaSecretProtector protector, string? stored) =>
        string.IsNullOrEmpty(stored) ? 0 : stored.Split(';').Where(protector.IsProtectedRecoveryCode).Distinct(StringComparer.Ordinal).Count();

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
        var userId = RequireUserId(rawUserId);
        var match = protector.FindMatchingRecoveryCodeIndex(userId, entries, code, cancellationToken);
        if (match < 0)
            return false;

        // Consume every occurrence, even if the store contains duplicate codes.
        var consumed = entries[match];
        var remaining = entries.Where(entry => entry != consumed && protector.IsProtectedRecoveryCode(entry));
        await replaceRawCodesAsync(remaining).ConfigureAwait(false);
        return true;
    }
}
