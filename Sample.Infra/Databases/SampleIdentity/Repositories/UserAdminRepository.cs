using DRN.Framework.Utils.DependencyInjection.Attributes;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Infra.Databases.SampleIdentity.Repositories;

[Scoped<IUserAdminRepository>]
public class UserAdminRepository(UserManager<SampleUser> userManager, RoleManager<IdentityRole> roleManager,
    SampleIdentityContext identityContext) : IUserAdminRepository
{
    internal const long BootstrapLockId = 0x53414D504C454144L;

    public Task<bool> IsInitialSetupCompleteAsync(CancellationToken cancellationToken = default) =>
        identityContext.Set<InitialAdminSetup>().AnyAsync(cancellationToken);

    public async Task<IdentityResult> CreateRegistrationAsync(SampleUser user, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await userManager.CreateAsync(user);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
               { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "UserNameIndex", TableName: "users" })
        {
            // Another registration can commit after Identity has validated the normalized username.
            identityContext.Entry(user).State = EntityState.Detached;
            return IdentityResult.Failed(userManager.ErrorDescriber.DuplicateUserName(user.UserName!));
        }
    }

    public async Task<SampleUser?> GetOrCreateInitialUserAsync(string email, CancellationToken cancellationToken = default)
    {
        if (await IsInitialSetupCompleteAsync(cancellationToken)) return null;

        await using var transaction = await identityContext.Database.BeginTransactionAsync(cancellationToken);
        await LockSetupAsync(cancellationToken);
        if (await IsInitialSetupCompleteAsync(cancellationToken)) return null;
        var existing = await userManager.FindByEmailAsync(email) ?? await userManager.FindByNameAsync(email);
        if (existing != null) return existing;

        var user = new SampleUser { UserName = email, Email = email };
        EnsureSucceeded(await userManager.CreateAsync(user));
        await transaction.CommitAsync(cancellationToken);
        return user;
    }

    public async Task<IdentityResult> ConfirmRegistrationAsync(SampleUser user, string code, CancellationToken cancellationToken = default)
    {
        if (await userManager.IsEmailConfirmedAsync(user))
            return IdentityResult.Failed(userManager.ErrorDescriber.InvalidToken());

        await using var transaction = await identityContext.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            // Identity checks the token and the store concurrency stamp before accepting the address.
            var confirmed = await userManager.ConfirmEmailAsync(user, code);
            if (!confirmed.Succeeded)
            {
                await RollbackAndResetStateAsync(transaction, user, reloadUser: true);
                return confirmed;
            }

            var finalized = await HasUnconfirmedCredentialsAsync(user, cancellationToken)
                ? await ClearUnconfirmedCredentialsAsync(user, cancellationToken)
                : await userManager.UpdateSecurityStampAsync(user);
            if (!finalized.Succeeded)
            {
                await RollbackAndResetStateAsync(transaction, user, reloadUser: true);
                return finalized;
            }

            await transaction.CommitAsync(cancellationToken);
            return IdentityResult.Success;
        }
        catch (Exception)
        {
            await RollbackAndResetStateAsync(transaction, user, reloadUser: false);
            throw;
        }
    }

    private async Task<bool> HasUnconfirmedCredentialsAsync(SampleUser user, CancellationToken cancellationToken) =>
        user.PasswordHash != null ||
        user.TwoFactorEnabled ||
        user.PhoneNumber != null ||
        user.PhoneNumberConfirmed ||
        await identityContext.UserRoles.AnyAsync(role => role.UserId == user.Id, cancellationToken) ||
        await identityContext.UserClaims.AnyAsync(
            claim => claim.UserId == user.Id && claim.ClaimType != UserClaims.InitialAdminCredentialGeneration, cancellationToken) ||
        await identityContext.UserTokens.AnyAsync(token => token.UserId == user.Id, cancellationToken) ||
        await identityContext.UserLogins.AnyAsync(login => login.UserId == user.Id, cancellationToken) ||
        await identityContext.UserPasskeys.AnyAsync(passkey => passkey.UserId == user.Id, cancellationToken);

    private async Task<IdentityResult> ClearUnconfirmedCredentialsAsync(SampleUser user, CancellationToken cancellationToken)
    {
        user.PasswordHash = null;
        user.TwoFactorEnabled = false;
        user.PhoneNumber = null;
        user.PhoneNumberConfirmed = false;
        var cleared = await userManager.UpdateSecurityStampAsync(user);
        if (!cleared.Succeeded) return cleared;
        await identityContext.UserTokens.Where(token => token.UserId == user.Id).ExecuteDeleteAsync(cancellationToken);
        await identityContext.UserLogins.Where(login => login.UserId == user.Id).ExecuteDeleteAsync(cancellationToken);
        await identityContext.UserPasskeys.Where(passkey => passkey.UserId == user.Id).ExecuteDeleteAsync(cancellationToken);

        // Older deployments could issue tickets to unconfirmed users. Clear unconfirmed claims and rotate the generation
        // while preserving existing UserRoles for legacy unconfirmed SystemAdmin upgrades.
        await identityContext.UserClaims.Where(claim => claim.UserId == user.Id).ExecuteDeleteAsync(cancellationToken);
        DetachTrackedAuthEntries(user.Id);
        identityContext.UserClaims.Add(new IdentityUserClaim<string>
        {
            UserId = user.Id, ClaimType = UserClaims.InitialAdminCredentialGeneration, ClaimValue = Guid.NewGuid().ToString("N")
        });
        await identityContext.SaveChangesAsync(cancellationToken);
        return IdentityResult.Success;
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

        DetachTrackedAuthEntries(user.Id);

        var userEntry = identityContext.Entry(user);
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

    private void DetachTrackedAuthEntries(string userId)
    {
        foreach (var entry in identityContext.ChangeTracker.Entries<IdentityUserToken<string>>()
                     .Where(entry => entry.Entity.UserId == userId)
                     .ToArray())
            entry.State = EntityState.Detached;
        foreach (var entry in identityContext.ChangeTracker.Entries<IdentityUserLogin<string>>()
                     .Where(entry => entry.Entity.UserId == userId)
                     .ToArray())
            entry.State = EntityState.Detached;
        foreach (var entry in identityContext.ChangeTracker.Entries<IdentityUserClaim<string>>()
                     .Where(entry => entry.Entity.UserId == userId)
                     .ToArray())
            entry.State = EntityState.Detached;
        foreach (var entry in identityContext.ChangeTracker.Entries<IdentityUserPasskey<string>>()
                     .Where(entry => entry.Entity.UserId == userId)
                     .ToArray())
            entry.State = EntityState.Detached;
    }

    public async Task<bool> IsCredentialCurrentAsync(SampleUser user, string? generation, CancellationToken cancellationToken = default) =>
        !await identityContext.UserClaims.AnyAsync(claim => claim.UserId == user.Id &&
            claim.ClaimType == UserClaims.InitialAdminCredentialGeneration && claim.ClaimValue != generation, cancellationToken);

    private Task<int> LockSetupAsync(CancellationToken cancellationToken) =>
        identityContext.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", [BootstrapLockId], cancellationToken);

    public async Task GrantInitialSystemAdminAsync(SampleUser user, CancellationToken cancellationToken = default)
    {
        if (await IsInitialSetupCompleteAsync(cancellationToken)) return;

        await using var transaction = await identityContext.Database.BeginTransactionAsync(cancellationToken);
        await LockSetupAsync(cancellationToken);
        // Another instance may have completed setup while this sign-in waited for the lock.
        if (await IsInitialSetupCompleteAsync(cancellationToken)) return;

        var role = await roleManager.FindByNameAsync(UserRoles.SystemAdmin);
        if (role == null)
        {
            role = new IdentityRole(UserRoles.SystemAdmin);
            EnsureSucceeded(await roleManager.CreateAsync(role));
        }

        if (!await identityContext.UserRoles.AnyAsync(membership => membership.RoleId == role.Id, cancellationToken))
            EnsureSucceeded(await userManager.AddToRoleAsync(user, UserRoles.SystemAdmin));

        identityContext.Set<InitialAdminSetup>().Add(new InitialAdminSetup());
        await identityContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static void EnsureSucceeded(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException($"Initial administrator setup failed ({string.Join(", ", result.Errors.Select(error => error.Code))}).");
    }
}
