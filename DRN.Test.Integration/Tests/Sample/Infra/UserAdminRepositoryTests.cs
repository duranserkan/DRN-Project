using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Sample.Domain.SampleIdentity.Users;
using Sample.Infra;
using Sample.Infra.Databases.SampleIdentity;
using Sample.Infra.Databases.SampleIdentity.Repositories;

namespace DRN.Test.Integration.Tests.Sample.Infra;

public class UserAdminRepositoryTests
{
    [Theory]
    [DataInline]
    public async Task Concurrent_Setup_Submissions_Should_Share_A_Passwordless_Account(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.Isolated.ApplyMigrationsAsync();
        using var first = context.CreateScope();
        using var second = context.CreateScope();
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        var accounts = await Task.WhenAll(first.ServiceProvider.GetRequiredService<IUserAdminRepository>().GetOrCreateInitialUserAsync(email),
            second.ServiceProvider.GetRequiredService<IUserAdminRepository>().GetOrCreateInitialUserAsync(email));
        accounts.Should().OnlyContain(user => user != null && user.Email == email && user.PasswordHash == null && !user.EmailConfirmed);
        accounts[0]!.Id.Should().Be(accounts[1]!.Id);
    }

    [Theory]
    [DataInline]
    public async Task Concurrent_Grants_Should_Complete_Once(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.Isolated.ApplyMigrationsAsync();
        using var first = context.CreateScope();
        using var second = context.CreateScope();
        var firstUsers = first.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var secondUsers = second.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var firstUser = new SampleUser { UserName = "first@example.test", Email = "first@example.test", EmailConfirmed = true };
        var secondUser = new SampleUser { UserName = "second@example.test", Email = "second@example.test", EmailConfirmed = true };
        (await firstUsers.CreateAsync(firstUser)).Succeeded.Should().BeTrue();
        (await secondUsers.CreateAsync(secondUser)).Succeeded.Should().BeTrue();

        await Task.WhenAll(first.ServiceProvider.GetRequiredService<IUserAdminRepository>().GrantInitialSystemAdminAsync(firstUser),
            second.ServiceProvider.GetRequiredService<IUserAdminRepository>().GrantInitialSystemAdminAsync(secondUser));

        var administrator = (await firstUsers.GetUsersInRoleAsync(UserRoles.SystemAdmin)).Should().ContainSingle().Which;
        var db = first.ServiceProvider.GetRequiredService<SampleIdentityContext>();
        (await db.Set<InitialAdminSetup>().CountAsync()).Should().Be(1);

        using var afterGrant = context.CreateScope();
        var users = afterGrant.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        (await users.DeleteAsync((await users.FindByIdAsync(administrator.Id))!)).Succeeded.Should().BeTrue();
        var replacement = new SampleUser { UserName = administrator.Email, Email = administrator.Email, EmailConfirmed = true };
        (await users.CreateAsync(replacement)).Succeeded.Should().BeTrue();
        await afterGrant.ServiceProvider.GetRequiredService<IUserAdminRepository>().GrantInitialSystemAdminAsync(replacement);
        (await users.IsInRoleAsync(replacement, UserRoles.SystemAdmin)).Should().BeFalse();

        using var lockScope = context.CreateScope();
        var lockDb = lockScope.ServiceProvider.GetRequiredService<SampleIdentityContext>();
        await using var heldLock = await lockDb.Database.BeginTransactionAsync();
        await lockDb.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", UserAdminRepository.BootstrapLockId);
        var postGrantLookup = await afterGrant.ServiceProvider.GetRequiredService<IUserAdminRepository>()
            .GetOrCreateInitialUserAsync("after-grant@example.test").WaitAsync(TimeSpan.FromSeconds(2));
        postGrantLookup.Should().BeNull();
    }

    [Theory]
    [DataInline]
    public async Task Failed_Grant_Should_Roll_Back_The_Role_And_Allow_A_Retry(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.Isolated.ApplyMigrationsAsync();
        using (var scope = context.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SampleIdentityContext>();
            var user = new SampleUser { UserName = "invalid user name", Email = "admin@example.test", EmailConfirmed = true };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            var admins = scope.ServiceProvider.GetRequiredService<IUserAdminRepository>();
            var grant = () => admins.GrantInitialSystemAdminAsync(user);
            await grant.Should().ThrowAsync<InvalidOperationException>().WithMessage("*InvalidUserName*");
        }

        using var retry = context.CreateScope();
        var store = retry.ServiceProvider.GetRequiredService<SampleIdentityContext>();
        (await store.Roles.AnyAsync()).Should().BeFalse();
        (await store.Set<InitialAdminSetup>().AnyAsync()).Should().BeFalse();
        var account = await store.Users.SingleAsync();
        var users = retry.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        (await users.SetUserNameAsync(account, "admin@example.test")).Succeeded.Should().BeTrue();
        await retry.ServiceProvider.GetRequiredService<IUserAdminRepository>().GrantInitialSystemAdminAsync(account);
        (await users.IsInRoleAsync(account, UserRoles.SystemAdmin)).Should().BeTrue();
    }

    [Theory]
    [DataInline]
    public async Task Upgrade_Should_Close_Setup_For_A_Previous_Admin_Role_With_No_Remaining_Members(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.Isolated.ApplyMigrationsAsync();
        using var scope = context.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleIdentityContext>();
        await db.Database.MigrateAsync("20251216174134_InitialMigration");
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var role = new IdentityRole(UserRoles.SystemAdmin);
        (await roles.CreateAsync(role)).Succeeded.Should().BeTrue();

        await db.Database.MigrateAsync();
        (await roles.DeleteAsync(role)).Succeeded.Should().BeTrue();
        (await db.Set<InitialAdminSetup>().SingleAsync()).Completed.Should().BeTrue();
    }
}
