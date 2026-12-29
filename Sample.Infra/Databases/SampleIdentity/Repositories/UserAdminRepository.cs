using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Infra.Databases.SampleIdentity.Repositories;

[Scoped<IUserAdminRepository>]
public class UserAdminRepository(UserManager<SampleUser> userManager, RoleManager<IdentityRole> roleManager,
    SampleIdentityContext identityContext, IUserStore<SampleUser>? store = null) : IUserAdminRepository
{
    internal const long BootstrapLockId = 0x53414D504C454144L;

    public Task<bool> IsInitialSetupCompleteAsync(CancellationToken cancellationToken = default) =>
        identityContext.Set<InitialAdminSetup>().AnyAsync(cancellationToken);

    public Task<IdentityResult> CreateRegistrationAsync(SampleUser user, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return userManager.CreateAsync(user);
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

        return await identityContext.UpdateUserAsync(user, UserUpdate.Registration, async () =>
        {
            // Identity checks the token and the store concurrency stamp before accepting the address.
            var result = await userManager.ConfirmEmailAsync(user, code);
            if (!result.Succeeded) return result;
            return await HasUnconfirmedCredentialsAsync(user, cancellationToken)
                ? await ClearUnconfirmedCredentialsAsync(user, cancellationToken)
                : await userManager.UpdateSecurityStampAsync(user);
        }, cancellationToken);
    }

    private async Task<bool> HasUnconfirmedCredentialsAsync(SampleUser user, CancellationToken cancellationToken) =>
        user.PasswordHash != null ||
        user.TwoFactorEnabled ||
        user.PhoneNumber != null ||
        user.PhoneNumberConfirmed ||
        await identityContext.Users.AnyAsync(account => account.Id == user.Id &&
            (identityContext.UserRoles.Any(role => role.UserId == account.Id) ||
             identityContext.UserClaims.Any(claim => claim.UserId == account.Id && claim.ClaimType != UserClaims.InitialAdminCredentialGeneration) ||
             identityContext.UserTokens.Any(token => token.UserId == account.Id) ||
             identityContext.UserLogins.Any(login => login.UserId == account.Id) ||
             identityContext.UserPasskeys.Any(passkey => passkey.UserId == account.Id)), cancellationToken);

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
        identityContext.DetachUserEntries(user.Id, UserUpdate.Registration);
        identityContext.UserClaims.Add(new IdentityUserClaim<string>
        {
            UserId = user.Id, ClaimType = UserClaims.InitialAdminCredentialGeneration, ClaimValue = Guid.NewGuid().ToString("N")
        });
        await identityContext.SaveChangesAsync(cancellationToken);
        return IdentityResult.Success;
    }

    public async Task<bool> IsCredentialCurrentAsync(SampleUser user, string? generation, CancellationToken cancellationToken = default) =>
        !await identityContext.UserClaims.AnyAsync(claim => claim.UserId == user.Id &&
            claim.ClaimType == UserClaims.InitialAdminCredentialGeneration && claim.ClaimValue != generation, cancellationToken);

    internal readonly record struct CredentialCheck([property: Sensitive, IgnoreLog] SampleUser? User, bool IsCurrent);

    internal async ValueTask<CredentialCheck?> CheckCookieUserAsync(UserManager<SampleUser> users, string userId, string? generation,
        CancellationToken cancellationToken)
    {
        // Custom Identity lookups can apply additional account rules.
        if (!ReferenceEquals(users, userManager) || users.GetType() != typeof(UserManager<SampleUser>) ||
            store?.GetType() != typeof(DrnProtectedUserStore<SampleUser, IdentityRole, SampleIdentityContext, string>))
            return null;

        // A tracked account can predate a stamp change or lockout in another scope.
        return await identityContext.Users.AsNoTracking().Where(user => user.Id == userId)
            .Select(user => new CredentialCheck(user, !identityContext.UserClaims.Any(claim => claim.UserId == user.Id &&
                claim.ClaimType == UserClaims.InitialAdminCredentialGeneration && claim.ClaimValue != generation)))
            .SingleOrDefaultAsync(cancellationToken);
    }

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
