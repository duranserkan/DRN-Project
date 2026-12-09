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
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var phoneUnchanged = string.Equals(user.PhoneNumber ?? string.Empty, model.PhoneNumber ?? string.Empty, StringComparison.Ordinal);
            var identityResult = phoneUnchanged
                ? IdentityResult.Success
                : await userManager.SetPhoneNumberAsync(user, model.PhoneNumber);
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

            return new UserProfileEditResult(identityResult, user);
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
}
