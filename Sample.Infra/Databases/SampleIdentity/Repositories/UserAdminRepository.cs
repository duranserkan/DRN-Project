using DRN.Framework.Utils.DependencyInjection.Attributes;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Infra.Databases.SampleIdentity.Repositories;

[Scoped<IUserAdminRepository>]
public class UserAdminRepository(UserManager<SampleUser> userManager, RoleManager<IdentityRole> roleManager,
    SampleIdentityContext identityContext) : IUserAdminRepository
{
    private const long BootstrapLockId = 0x53414D504C454144L;

    public async Task GrantInitialSystemAdminAsync(SampleUser user)
    {
        var completed = identityContext.Set<InitialAdminSetup>();
        if (await completed.AnyAsync()) return;

        await using var transaction = await identityContext.Database.BeginTransactionAsync();
        await identityContext.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", BootstrapLockId);
        // Another instance may have completed setup while this sign-in waited for the lock.
        if (await completed.AnyAsync()) return;

        var role = await roleManager.FindByNameAsync(UserRoles.SystemAdmin);
        if (role == null)
        {
            role = new IdentityRole(UserRoles.SystemAdmin);
            EnsureSucceeded(await roleManager.CreateAsync(role));
        }

        if (!await identityContext.UserRoles.AnyAsync(membership => membership.RoleId == role.Id))
            EnsureSucceeded(await userManager.AddToRoleAsync(user, UserRoles.SystemAdmin));

        completed.Add(new InitialAdminSetup());
        await identityContext.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    private static void EnsureSucceeded(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException($"Initial administrator setup failed ({string.Join(", ", result.Errors.Select(error => error.Code))}).");
    }
}
