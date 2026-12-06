using DRN.Framework.Utils.DependencyInjection.Attributes;
using Microsoft.AspNetCore.Identity;
using Npgsql;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Infra.Databases.SampleIdentity.Repositories;

[Scoped<IUserAdminRepository>]
public class UserAdminRepository(UserManager<SampleUser> userManager, RoleManager<IdentityRole> roleManager,
    SampleIdentityContext identityContext) : IUserAdminRepository
{
    private const long BootstrapLockId = 0x53414D504C454144L;

    public Task<bool> IsInitialSetupCompleteAsync() => identityContext.Set<InitialAdminSetup>().AnyAsync();

    public async Task<IdentityResult> CreateRegistrationAsync(SampleUser user, string password)
    {
        try
        {
            return await userManager.CreateAsync(user, password);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
               { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "UserNameIndex", TableName: "users" })
        {
            // Another registration can commit after Identity has validated the normalized username.
            identityContext.Entry(user).State = EntityState.Detached;
            return IdentityResult.Failed(userManager.ErrorDescriber.DuplicateUserName(user.UserName!));
        }
    }

    public async Task<SampleUser?> GetOrCreateInitialUserAsync(string email)
    {
        if (await IsInitialSetupCompleteAsync()) return null;

        await using var transaction = await identityContext.Database.BeginTransactionAsync();
        await LockSetupAsync();
        if (await IsInitialSetupCompleteAsync()) return null;
        if (await userManager.FindByEmailAsync(email) is { } existing) return existing;

        var user = new SampleUser { UserName = email, Email = email };
        EnsureSucceeded(await userManager.CreateAsync(user));
        await transaction.CommitAsync();
        return user;
    }

    public async Task<IdentityResult> ConfirmInitialUserAsync(SampleUser user, string code)
    {
        await using var transaction = await identityContext.Database.BeginTransactionAsync();
        await LockSetupAsync();
        var clearCredentials = !await userManager.IsEmailConfirmedAsync(user) &&
                               (!await IsInitialSetupCompleteAsync() || await userManager.IsInRoleAsync(user, UserRoles.SystemAdmin));
        // Identity checks the token and the store concurrency stamp before accepting the address.
        var confirmed = await userManager.ConfirmEmailAsync(user, code);
        if (!confirmed.Succeeded) return confirmed;
        if (clearCredentials)
        {
            var cleared = await ClearUnconfirmedCredentialsAsync(user);
            if (!cleared.Succeeded) return cleared;
        }
        await transaction.CommitAsync();
        return IdentityResult.Success;
    }

    private async Task<IdentityResult> ClearUnconfirmedCredentialsAsync(SampleUser user)
    {
        user.TwoFactorEnabled = false;
        user.PhoneNumber = null;
        user.PhoneNumberConfirmed = false;
        var cleared = await userManager.RemovePasswordAsync(user);
        if (!cleared.Succeeded) return cleared;
        await identityContext.UserTokens.Where(token => token.UserId == user.Id).ExecuteDeleteAsync();
        await identityContext.UserLogins.Where(login => login.UserId == user.Id).ExecuteDeleteAsync();
        if (identityContext.Model.FindEntityType(typeof(IdentityUserPasskey<string>)) != null)
            await identityContext.UserPasskeys.Where(passkey => passkey.UserId == user.Id).ExecuteDeleteAsync();

        // Older deployments could issue tickets to unconfirmed users. The new generation survives normal MFA enrollment.
        await identityContext.UserClaims.Where(claim => claim.UserId == user.Id && claim.ClaimType == UserClaims.InitialAdminCredentialGeneration)
            .ExecuteDeleteAsync();
        identityContext.UserClaims.Add(new IdentityUserClaim<string>
        {
            UserId = user.Id, ClaimType = UserClaims.InitialAdminCredentialGeneration, ClaimValue = Guid.NewGuid().ToString("N")
        });
        await identityContext.SaveChangesAsync();
        return IdentityResult.Success;
    }

    public async Task<bool> IsCredentialCurrentAsync(SampleUser user, string? generation) =>
        !await identityContext.UserClaims.AnyAsync(claim => claim.UserId == user.Id &&
            claim.ClaimType == UserClaims.InitialAdminCredentialGeneration && claim.ClaimValue != generation);

    private Task LockSetupAsync() =>
        identityContext.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", BootstrapLockId);

    public async Task GrantInitialSystemAdminAsync(SampleUser user)
    {
        if (await IsInitialSetupCompleteAsync()) return;

        await using var transaction = await identityContext.Database.BeginTransactionAsync();
        await LockSetupAsync();
        // Another instance may have completed setup while this sign-in waited for the lock.
        if (await IsInitialSetupCompleteAsync()) return;

        var role = await roleManager.FindByNameAsync(UserRoles.SystemAdmin);
        if (role == null)
        {
            role = new IdentityRole(UserRoles.SystemAdmin);
            EnsureSucceeded(await roleManager.CreateAsync(role));
        }

        if (!await identityContext.UserRoles.AnyAsync(membership => membership.RoleId == role.Id))
            EnsureSucceeded(await userManager.AddToRoleAsync(user, UserRoles.SystemAdmin));

        identityContext.Set<InitialAdminSetup>().Add(new InitialAdminSetup());
        await identityContext.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    private static void EnsureSucceeded(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException($"Initial administrator setup failed ({string.Join(", ", result.Errors.Select(error => error.Code))}).");
    }
}
