using System.Diagnostics.CodeAnalysis;
using System.Net.Mail;
using System.Security.Cryptography;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Npgsql;

namespace DRN.Framework.EntityFramework.Context.Identity;

[SuppressMessage("SonarQube", "S2436",
    Justification = "IdentityBuilder closes the EF UserStore with the user, role, context and key types from the registered Identity model.")]
public class DrnProtectedUserStore<TUser, TRole, TContext, TKey>(
    TContext context,
    IIdentityMfaSecretProtector protector,
    IdentityErrorDescriber? describer = null)
    : UserStore<TUser, TRole, TContext, TKey>(context, describer), IStagedIdentityStore<TUser>, IIdentityAttemptStore<TUser>
    where TUser : IdentityUser<TKey>
    where TRole : IdentityRole<TKey>
    where TContext : DbContext, IDrnContextIdentity
    where TKey : IEquatable<TKey>
{
    private readonly IIdentityMfaSecretProtector _protector = protector ?? throw new ArgumentNullException(nameof(protector));
    private readonly IdentityAttempt<TUser, TKey> _attempt = new(context);

    public bool IsAttemptActive => _attempt.IsActive;

    public Task<TResult> ExecuteAttemptAsync<TResult>(TUser user, Func<Task<TResult>> attempt, CancellationToken cancellationToken) =>
        _attempt.ExecuteAsync(user, attempt, cancellationToken);

    public void DiscardChanges(TUser user) => DrnProtectedUserStoreHelper.DiscardChanges(Context, user);

    public override Task<IdentityResult> CreateAsync(TUser user, CancellationToken cancellationToken = default) =>
        DrnProtectedUserStoreHelper.CreateAsync<TUser, TKey>(this, Context, user, ErrorDescriber, base.CreateAsync, cancellationToken);

    public override Task<IdentityResult> UpdateAsync(TUser user, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        return DrnProtectedUserStoreHelper.SaveAsync(Context, user, ErrorDescriber, base.UpdateAsync, cancellationToken,
            AutoSaveChanges ? _attempt : null);
    }

    public override async Task SetAuthenticatorKeyAsync(TUser user, string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(key);

        await DrnProtectedUserStoreHelper.SetAuthenticatorKeyAsync(this, user, ConvertIdToString(user.Id), key,
            _protector, base.SetAuthenticatorKeyAsync, cancellationToken);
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

    public override Task<int> CountCodesAsync(TUser user, CancellationToken cancellationToken) =>
        DrnProtectedUserStoreHelper.CountCodesAsync(this, user, _protector, cancellationToken);

    public override Task<bool> RedeemCodeAsync(TUser user, string code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(code);

        return DrnProtectedUserStoreHelper.RedeemCodeAsync(this, user, _protector, ConvertIdToString(user.Id),
            code, base.ReplaceCodesAsync, cancellationToken);
    }
}

[SuppressMessage("SonarQube", "S2436",
    Justification = "IdentityBuilder closes the EF UserOnlyStore with the user, context and key types from the registered Identity model.")]
public class DrnProtectedUserOnlyStore<TUser, TContext, TKey>(
    TContext context,
    IIdentityMfaSecretProtector protector,
    IdentityErrorDescriber? describer = null)
    : UserOnlyStore<TUser, TContext, TKey>(context, describer), IStagedIdentityStore<TUser>, IIdentityAttemptStore<TUser>
    where TUser : IdentityUser<TKey>
    where TContext : DbContext, IDrnContextIdentity
    where TKey : IEquatable<TKey>
{
    private readonly IIdentityMfaSecretProtector _protector = protector ?? throw new ArgumentNullException(nameof(protector));
    private readonly IdentityAttempt<TUser, TKey> _attempt = new(context);

    public bool IsAttemptActive => _attempt.IsActive;

    public Task<TResult> ExecuteAttemptAsync<TResult>(TUser user, Func<Task<TResult>> attempt, CancellationToken cancellationToken) =>
        _attempt.ExecuteAsync(user, attempt, cancellationToken);

    public void DiscardChanges(TUser user) => DrnProtectedUserStoreHelper.DiscardChanges(Context, user);

    public override Task<IdentityResult> CreateAsync(TUser user, CancellationToken cancellationToken = default) =>
        DrnProtectedUserStoreHelper.CreateAsync<TUser, TKey>(this, Context, user, ErrorDescriber, base.CreateAsync, cancellationToken);

    public override Task<IdentityResult> UpdateAsync(TUser user, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        return DrnProtectedUserStoreHelper.SaveAsync(Context, user, ErrorDescriber, base.UpdateAsync, cancellationToken,
            AutoSaveChanges ? _attempt : null);
    }

    public override async Task SetAuthenticatorKeyAsync(TUser user, string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(key);

        await DrnProtectedUserStoreHelper.SetAuthenticatorKeyAsync(this, user, ConvertIdToString(user.Id), key,
            _protector, base.SetAuthenticatorKeyAsync, cancellationToken);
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

    public override Task<int> CountCodesAsync(TUser user, CancellationToken cancellationToken) =>
        DrnProtectedUserStoreHelper.CountCodesAsync(this, user, _protector, cancellationToken);

    public override Task<bool> RedeemCodeAsync(TUser user, string code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(code);

        return DrnProtectedUserStoreHelper.RedeemCodeAsync(this, user, _protector, ConvertIdToString(user.Id),
            code, base.ReplaceCodesAsync, cancellationToken);
    }
}

internal static class DrnProtectedUserStoreHelper
{
    internal const string InternalLoginProvider = "[AspNetUserStore]";
    internal const string RecoveryCodesTokenName = "RecoveryCodes";

    internal static async Task SetAuthenticatorKeyAsync<TUser, TStore>(TStore store, TUser user, string? rawUserId, string key,
        IIdentityMfaSecretProtector protector, Func<TUser, string, CancellationToken, Task> setProtectedKeyAsync,
        CancellationToken cancellationToken)
        where TUser : class
        where TStore : IUserAuthenticationTokenStore<TUser>, IUserAuthenticatorKeyStore<TUser>
    {
        var userId = RequireUserId(rawUserId);
        var marker = await store.GetTokenAsync(user, AuthenticatorReplay.Provider, AuthenticatorReplay.Name, cancellationToken);
        var rotate = false;
        if (marker != null)
        {
            try
            {
                rotate = !SameKey(await store.GetAuthenticatorKeyAsync(user, cancellationToken), key);
            }
            catch (CryptographicException)
            {
                // An explicit replacement must work even if the previous key can no longer be decrypted.
                rotate = true;
            }
        }
        await setProtectedKeyAsync(user, protector.ProtectAuthenticatorKey(userId, key), cancellationToken);
        if (rotate)
            await store.RemoveTokenAsync(user, AuthenticatorReplay.Provider, AuthenticatorReplay.Name, cancellationToken);
    }

    // Re-encryption, Base32 case and optional padding do not change the authenticator secret.
    private static bool SameKey(string? current, string key) =>
        current != null && current.AsSpan().TrimEnd('=').Equals(key.AsSpan().TrimEnd('='), StringComparison.OrdinalIgnoreCase);

    internal static void DetachFactors<TKey>(DbContext context, IdentityUser<TKey> user, bool changedOnly = false) where TKey : IEquatable<TKey>
    {
        // Detaching while enumerating the tracker invalidates its enumerator.
        List<EntityEntry<IdentityUserToken<TKey>>>? factors = null;
        foreach (var entry in context.ChangeTracker.Entries<IdentityUserToken<TKey>>())
        {
            if (changedOnly && entry.State == EntityState.Unchanged) continue;
            if (entry.Entity.UserId.Equals(user.Id) && IsFactor(entry.Entity))
                (factors ??= []).Add(entry);
        }

        if (factors == null) return;
        foreach (var factor in factors)
            factor.State = EntityState.Detached;
    }

    internal static void DiscardChanges<TKey>(DbContext context, IdentityUser<TKey> user) where TKey : IEquatable<TKey>
    {
        if (!context.ChangeTracker.AutoDetectChangesEnabled) context.ChangeTracker.DetectChanges();
        // A validator can fail before UpdateAsync, leaving the user and factor rows tracked for a later save.
        DetachFactors(context, user, changedOnly: true);

        var account = context.Entry(user);
        if (account.State == EntityState.Modified)
        {
            account.CurrentValues.SetValues(account.OriginalValues);
            account.State = EntityState.Unchanged;
        }
    }

    private static bool IsFactor<TKey>(IdentityUserToken<TKey> token) where TKey : IEquatable<TKey> =>
        token is { LoginProvider: InternalLoginProvider, Name: "AuthenticatorKey" or RecoveryCodesTokenName }
            or { LoginProvider: IdentityFactorTokens.Provider, Name: IdentityFactorTokens.Recovery } || IsReplayMarker(token);

    private static bool IsReplayMarker<TKey>(IdentityUserToken<TKey> token) where TKey : IEquatable<TKey> =>
        token is { LoginProvider: AuthenticatorReplay.Provider, Name: AuthenticatorReplay.Name };

    internal static bool HasOnlyReplayChange<TKey>(DbContext context, IdentityUser<TKey> user) where TKey : IEquatable<TKey>
    {
        var account = context.Entry(user);
        if (account.State != EntityState.Unchanged || account.Metadata.FindProperty(nameof(user.ConcurrencyStamp))?.IsConcurrencyToken != true)
            return false;

        // Entries() detects snapshot changes unless the host has disabled automatic detection.
        if (!context.ChangeTracker.AutoDetectChangesEnabled) context.ChangeTracker.DetectChanges();
        var foundMarker = false;
        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State == EntityState.Unchanged) continue;
            if (foundMarker || entry.State is not (EntityState.Added or EntityState.Modified) ||
                entry.Entity is not IdentityUserToken<TKey> marker)
                return false;
            if (!IsReplayMarker(marker) || !marker.UserId.Equals(user.Id) || string.IsNullOrEmpty(marker.Value))
                return false;
            foundMarker = true;
        }

        return foundMarker;
    }

    private static async Task<IdentityResult> SaveReplayAsync<TKey>(DbContext context, IdentityUser<TKey> user,
        IdentityErrorDescriber errors, CancellationToken cancellationToken) where TKey : IEquatable<TKey>
    {
        // UserManager has already validated and normalized this account. Keep the original stamp
        // for EF's concurrency check without marking every user column modified.
        var stamp = context.Entry(user).Property(nameof(user.ConcurrencyStamp));
        stamp.CurrentValue = Guid.NewGuid().ToString();
        stamp.IsModified = true;
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return IdentityResult.Success;
        }
        catch (DbUpdateConcurrencyException)
        {
            return IdentityResult.Failed(errors.ConcurrencyFailure());
        }
    }

    internal static async Task<IdentityResult> CreateAsync<TUser, TKey>(IUserStore<TUser> store, DbContext context, TUser user,
        IdentityErrorDescriber errors, Func<TUser, CancellationToken, Task<IdentityResult>> create, CancellationToken cancellationToken)
        where TUser : IdentityUser<TKey> where TKey : IEquatable<TKey>
    {
        var id = await store.GetUserIdAsync(user, cancellationToken).ConfigureAwait(false);
        if (id?.Contains('@') == true && MailAddress.TryCreate(id, out _))
            return IdentityResult.Failed(new IdentityError
            {
                Code = "InvalidUserId",
                Description = "An email address cannot be used as an account ID."
            });

        return await SaveAsync<TUser, TKey>(context, user, errors, create, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<IdentityResult> SaveAsync<TUser, TKey>(DbContext context, TUser user, IdentityErrorDescriber errors,
        Func<TUser, CancellationToken, Task<IdentityResult>> save, CancellationToken cancellationToken,
        IdentityAttempt<TUser, TKey>? replayAttempt = null) where TUser : IdentityUser<TKey> where TKey : IEquatable<TKey>
    {
        try
        {
            if (replayAttempt?.CanSaveReplay(user) == true)
                return await SaveReplayAsync(context, user, errors, cancellationToken).ConfigureAwait(false);
            return await save(user, cancellationToken).ConfigureAwait(false);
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

    private static Task<string?> ReadCodesAsync<TUser>(IUserAuthenticationTokenStore<TUser> store, TUser user,
        CancellationToken cancellationToken) where TUser : class =>
        store.GetTokenAsync(user, InternalLoginProvider, RecoveryCodesTokenName, cancellationToken);

    internal static async Task<int> CountCodesAsync<TUser>(IUserAuthenticationTokenStore<TUser> store, TUser user,
        IIdentityMfaSecretProtector protector, CancellationToken cancellationToken) where TUser : class
    {
        var stored = await ReadCodesAsync(store, user, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrEmpty(stored) ? 0 : stored.Split(';').Where(protector.IsProtectedRecoveryCode).Distinct(StringComparer.Ordinal).Count();
    }

    internal static string RequireUserId(string? userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return userId;
    }

    internal static async Task<bool> RedeemCodeAsync<TUser>(
        IUserAuthenticationTokenStore<TUser> store,
        TUser user,
        IIdentityMfaSecretProtector protector,
        string? rawUserId,
        string code,
        Func<TUser, IEnumerable<string>, CancellationToken, Task> replaceRawCodesAsync,
        CancellationToken cancellationToken) where TUser : class
    {
        if (code.Length is 0 or > IIdentityMfaSecretProtector.MaxRecoveryCodeLength)
            return false;

        var stored = await ReadCodesAsync(store, user, cancellationToken).ConfigureAwait(false);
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
        await replaceRawCodesAsync(user, remaining, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
