using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore.Storage;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Infra.Databases.SampleIdentity.Repositories;

[Scoped<IUserProfileRepository>]
public class UserProfileRepository(UserManager<SampleUser> userManager, IUserClaimRepository userClaimRepository, SampleIdentityContext context)
    : IUserProfileRepository
{
    public async Task<UserProfileEditResult> UpdateUserProfileAsync(UserProfileModel model, SampleUser user, CancellationToken cancellationToken = default)
    {
        var normalizedPhone = string.IsNullOrEmpty(model.PhoneNumber) ? null : model.PhoneNumber;

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            // Lock the user row inside the transaction so concurrent phone updates cannot bypass the unchanged-phone check.
            await context.Database.ExecuteSqlAsync(
                $"SELECT 1 FROM sample_identity_context.users WHERE id = {user.Id} FOR NO KEY UPDATE",
                cancellationToken);

            var persisted = await context.Users.AsNoTracking()
                .Where(candidate => candidate.Id == user.Id)
                .Select(candidate => new PersistedPhoneState(candidate.PhoneNumber, candidate.ConcurrencyStamp))
                .SingleOrDefaultAsync(cancellationToken);

            var phoneUnchanged = persisted != null &&
                                 string.Equals(persisted.PhoneNumber, normalizedPhone, StringComparison.Ordinal) &&
                                 string.Equals(persisted.ConcurrencyStamp, user.ConcurrencyStamp, StringComparison.Ordinal);
            var identityResult = phoneUnchanged
                ? IdentityResult.Success
                : await userManager.SetPhoneNumberAsync(user, normalizedPhone);
            if (!identityResult.Succeeded)
            {
                await RollbackAndResetStateAsync(transaction, user, reloadUser: true);
                return new UserProfileEditResult(identityResult, user);
            }

            var claimResult = await userClaimRepository.UpdateSlimUiClaimAsync(user, model.SlimUI);
            if (!claimResult.Succeeded)
            {
                await RollbackAndResetStateAsync(transaction, user, reloadUser: true);
                return new UserProfileEditResult(claimResult, user);
            }

            await transaction.CommitAsync(cancellationToken);

            return new UserProfileEditResult(identityResult, user) { RequiresNewSignIn = !phoneUnchanged };
        }
        catch (Exception)
        {
            await RollbackAndResetStateAsync(transaction, user, reloadUser: false);
            throw;
        }
    }

    private async Task RollbackAndResetStateAsync(IDbContextTransaction transaction, SampleUser user, bool reloadUser)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            // Keep the primary failure intact if rollback fails on a broken connection.
            reloadUser = false;
        }

        foreach (var entry in context.ChangeTracker.Entries<IdentityUserClaim<string>>()
                     .Where(entry => entry.Entity.UserId == user.Id)
                     .ToArray())
            entry.State = EntityState.Detached;

        var userEntry = context.Entry(user);
        if (userEntry.State == EntityState.Detached)
            return;

        if (reloadUser)
        {
            try
            {
                await userEntry.ReloadAsync(CancellationToken.None);
                return;
            }
            catch (Exception)
            {
                // Fall back to detaching so callers do not observe uncommitted edits.
            }
        }

        userEntry.State = EntityState.Detached;
    }

    private sealed record PersistedPhoneState([property: Personal] string? PhoneNumber, string? ConcurrencyStamp);
}
