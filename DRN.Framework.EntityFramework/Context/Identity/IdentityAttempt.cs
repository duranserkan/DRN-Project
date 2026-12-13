using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace DRN.Framework.EntityFramework.Context.Identity;

internal sealed class IdentityAttempt<TUser, TKey>(DbContext context)
    where TUser : IdentityUser<TKey>
    where TKey : IEquatable<TKey>
{
    private readonly AsyncLocal<TUser?> _current = new();
    internal bool IsActive => _current.Value != null;
    private bool IsCurrent(TUser user) => _current.Value is { } current && ReferenceEquals(current, user);

    internal bool CanSaveReplay(TUser user) =>
        IsCurrent(user) && context.Database.CurrentTransaction != null && DrnProtectedUserStoreHelper.HasOnlyReplayChange(context, user);

    private bool HasPendingChanges()
    {
        // A replay save must never discover and persist an edit missed at the attempt boundary.
        if (!context.ChangeTracker.AutoDetectChangesEnabled) context.ChangeTracker.DetectChanges();
        return context.ChangeTracker.HasChanges();
    }

    internal async Task<TResult> ExecuteAsync<TResult>(TUser user, Func<Task<TResult>> attempt, CancellationToken cancellationToken)
    {
        if (IsCurrent(user))
            return await attempt();

        if (IsActive || !context.Database.IsRelational() || context.Database.CurrentTransaction != null ||
            System.Transactions.Transaction.Current != null || HasPendingChanges())
            throw new InvalidOperationException("Identity verification requires an independent, clean relational unit of work.");

        var decisionStarted = false;
        return await context.Database.CreateExecutionStrategy().ExecuteAsync(ExecuteTransactionAsync, cancellationToken);

        async Task<TResult> ExecuteTransactionAsync(CancellationToken token)
        {
            // Acquiring the lock can be retried. Replaying a decision could count it twice after an uncertain commit.
            if (decisionStarted)
                throw new InvalidOperationException("Cannot retry an Identity decision that has already started.");

            await using var transaction = await context.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
            var entry = context.Entry(user);
            await LockAndRefreshAsync(entry, token);
            // FindAsync can return a tracked token from a pre-check or a rolled-back save.
            DrnProtectedUserStoreHelper.DetachFactors(context, user);

            decisionStarted = true;
            _current.Value = user;
            try
            {
                var result = await attempt();
                if (HasPendingChanges())
                    throw new InvalidOperationException("An Identity attempt left uncommitted changes.");
                await transaction.CommitAsync(token);
                return result;
            }
            catch
            {
                // A rolled-back SaveChanges can still have accepted the new values in memory.
                DrnProtectedUserStoreHelper.DetachFactors(context, user);
                entry.State = EntityState.Detached;
                throw;
            }
            finally
            {
                _current.Value = null;
            }
        }
    }

    private async Task LockAndRefreshAsync(EntityEntry<TUser> entry, CancellationToken cancellationToken)
    {
        var user = entry.Entity;
        var users = context.Set<TUser>();
        // Only the SQL template is shared across contexts using this mapping. Each transaction binds its own account ID.
        var sql = users.EntityType.GetOrAddRuntimeAnnotationValue("DRN:IdentityLockSql", BuildLockSql, context);
        if (context.Database.IsNpgsql())
        {
            // Limit contention on one account without relaxing a stricter deployment timeout.
            await context.Database.ExecuteSqlRawAsync(
                "SELECT set_config('lock_timeout', LEAST(NULLIF(setting::int, 0), 2000)::text, true) FROM pg_settings WHERE name = 'lock_timeout'",
                cancellationToken);
        }

        if (!string.IsNullOrEmpty(sql))
        {
            // Read the latest row under the lock, even if the caller already tracked this user.
            var current = await users.FromSqlRaw(sql, user.Id)
                .AsNoTracking().IgnoreAutoIncludes().SingleOrDefaultAsync(cancellationToken);
            if (current == null || !current.Id.Equals(user.Id) || current.SecurityStamp != user.SecurityStamp ||
                current.TwoFactorEnabled != user.TwoFactorEnabled)
                throw new DbUpdateConcurrencyException("The Identity account or factor changed.");

            entry.CurrentValues.SetValues(current);
            entry.OriginalValues.SetValues(current);
            entry.State = EntityState.Unchanged;
            return;
        }

        // Retain provider-independent serialization for other relational stores and nonstandard mappings.
        var affected = await users
            .Where(account => account.Id.Equals(user.Id) && account.SecurityStamp == user.SecurityStamp &&
                              account.TwoFactorEnabled == user.TwoFactorEnabled)
            .ExecuteUpdateAsync(update => update.SetProperty(account => account.ConcurrencyStamp, account => account.ConcurrencyStamp),
                cancellationToken);
        if (affected != 1)
            throw new DbUpdateConcurrencyException("The Identity account or factor changed.");
        await entry.ReloadAsync(cancellationToken);
    }

    private static string BuildLockSql(DbContext? database)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (!database.Database.IsNpgsql()) return string.Empty;
        var entity = database.Set<TUser>().EntityType;
        if (StoreObjectIdentifier.Create(entity, StoreObjectType.Table) is not { } table) return string.Empty;

        // Copying a detached row only works when all state lives on one CLR object.
        var requiresEfReload = entity.BaseType != null || entity.GetDerivedTypes().Any() ||
                               entity.GetTableMappings().Count() != 1 || entity.GetComplexProperties().Any() ||
                               entity.GetProperties().Any(property => property.IsShadowProperty() || property.GetColumnName(table) is null or "xmin");
        if (requiresEfReload) return string.Empty;

        var id = entity.FindProperty(nameof(IdentityUser<TKey>.Id));
        if (id == null || id.GetTypeMapping().Converter != null ||
            id.GetColumnName(table) is not { } column)
            return string.Empty;

        // Only delimited EF metadata enters the format string. The account ID is a bound parameter.
        var helper = database.GetService<ISqlGenerationHelper>();
        var name = helper.DelimitIdentifier(table.Name, table.Schema);
        var key = helper.DelimitIdentifier(column);
        var prefix = $"SELECT * FROM {name} WHERE {key} = ";
        return prefix.Replace("{", "{{").Replace("}", "}}") + "{0} FOR NO KEY UPDATE";
    }
}
