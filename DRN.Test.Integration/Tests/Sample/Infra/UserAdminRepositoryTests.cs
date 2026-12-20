using System.Security.Claims;
using DRN.Test.Integration.Helpers;
using Microsoft.AspNetCore.DataProtection;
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
        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));
        using var first = context.CreateScope();
        using var second = context.CreateScope();
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        var accounts = await Task.WhenAll(first.ServiceProvider.GetRequiredService<IUserAdminRepository>().GetOrCreateInitialUserAsync(email),
            second.ServiceProvider.GetRequiredService<IUserAdminRepository>().GetOrCreateInitialUserAsync(email));
        accounts.Should().OnlyContain(user => user != null && user.Email == email && user.PasswordHash == null && !user.EmailConfirmed);
        accounts[0]!.Id.Should().Be(accounts[1]!.Id);
        (await first.ServiceProvider.GetRequiredService<IUserAdminRepository>().IsInitialSetupCompleteAsync()).Should().BeFalse();
    }

    [Theory]
    [DataInline]
    public async Task Concurrent_Grants_Should_Complete_Once(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await PrivatePostgresDatabase.MigrateSampleAsync(context);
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
        await PrivatePostgresDatabase.MigrateSampleAsync(context);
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

    [Theory]
    [DataInline(false, false)]
    [DataInline(true, true)]
    [DataInline(true, false)]
    public async Task ConfirmRegistrationAsync_Should_Clear_Credentials_Only_When_Preexisting_Credentials_Exist(
        DrnTestContext context, bool hasLegacyCredentials, bool includePassword)
    {
        context.ServiceCollection.AddSampleInfraServices();
        context.ServiceCollection.AddDataProtection().UseEphemeralDataProtectionProvider();
        new IdentityBuilder(typeof(SampleUser), context.ServiceCollection).AddDefaultTokenProviders();
        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));

        var credentials = CredentialsProvider.GenerateCredentials();
        string userId;
        string initialStamp;
        string code;
        using (var seed = context.CreateScope())
        {
            var users = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var admins = seed.ServiceProvider.GetRequiredService<IUserAdminRepository>();
            var account = new SampleUser { UserName = credentials.EmailAddress, Email = credentials.EmailAddress };
            if (hasLegacyCredentials)
            {
                account.PhoneNumber = "+15551234567";
                account.PhoneNumberConfirmed = true;
                if (includePassword)
                    (await users.CreateAsync(account, credentials.Password)).Succeeded.Should().BeTrue();
                else
                    (await admins.CreateRegistrationAsync(account)).Succeeded.Should().BeTrue();
                (await users.ResetAuthenticatorKeyAsync(account)).Succeeded.Should().BeTrue();
                (await users.SetTwoFactorEnabledAsync(account, true)).Succeeded.Should().BeTrue();
                await users.GenerateNewTwoFactorRecoveryCodesAsync(account, 1);
                (await users.AddLoginAsync(account, new UserLoginInfo("legacy", Guid.NewGuid().ToString("N"), "Legacy"))).Succeeded.Should().BeTrue();
            }
            else
                (await admins.CreateRegistrationAsync(account)).Succeeded.Should().BeTrue();

            userId = account.Id;
            initialStamp = (await users.GetSecurityStampAsync(account))!;
            code = await users.GenerateEmailConfirmationTokenAsync(account);
        }

        using (var confirm = context.CreateScope())
        {
            var users = confirm.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var admins = confirm.ServiceProvider.GetRequiredService<IUserAdminRepository>();
            var account = (await users.FindByIdAsync(userId))!;
            (await admins.ConfirmRegistrationAsync(account, code)).Succeeded.Should().BeTrue();
        }

        using var verify = context.CreateScope();
        var verifyUsers = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var verifyAdmins = verify.ServiceProvider.GetRequiredService<IUserAdminRepository>();
        var db = verify.ServiceProvider.GetRequiredService<SampleIdentityContext>();
        var confirmed = (await verifyUsers.FindByIdAsync(userId))!;
        (await verifyUsers.IsEmailConfirmedAsync(confirmed)).Should().BeTrue();
        (await verifyUsers.GetSecurityStampAsync(confirmed)).Should().NotBe(initialStamp);
        (await verifyAdmins.ConfirmRegistrationAsync(confirmed, code)).Succeeded.Should().BeFalse();

        var generations = await db.UserClaims
            .Where(claim => claim.UserId == userId && claim.ClaimType == UserClaims.InitialAdminCredentialGeneration)
            .Select(claim => claim.ClaimValue)
            .ToArrayAsync();
        if (hasLegacyCredentials)
        {
            (await verifyUsers.CheckPasswordAsync(confirmed, credentials.Password)).Should().BeFalse();
            (await verifyUsers.GetTwoFactorEnabledAsync(confirmed)).Should().BeFalse();
            (await verifyUsers.GetPhoneNumberAsync(confirmed)).Should().BeNull();
            (await verifyUsers.IsPhoneNumberConfirmedAsync(confirmed)).Should().BeFalse();
            confirmed.PhoneNumberConfirmed.Should().BeFalse();
            (await verifyUsers.GetAuthenticatorKeyAsync(confirmed)).Should().BeNull();
            (await verifyUsers.CountRecoveryCodesAsync(confirmed)).Should().Be(0);
            (await verifyUsers.GetLoginsAsync(confirmed)).Should().BeEmpty();
            var generation = generations.Should().ContainSingle().Which;
            generation.Should().NotBeNullOrEmpty();
            (await verifyAdmins.IsCredentialCurrentAsync(confirmed, null)).Should().BeFalse();
            (await verifyAdmins.IsCredentialCurrentAsync(confirmed, generation)).Should().BeTrue();
        }
        else
        {
            generations.Should().BeEmpty();
            (await verifyAdmins.IsCredentialCurrentAsync(confirmed, null)).Should().BeTrue();
        }
    }

    [Theory]
    [DataInline]
    public async Task Concurrent_Confirmations_Should_Accept_The_Same_Token_Only_Once(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        context.ServiceCollection.AddDataProtection().UseEphemeralDataProtectionProvider();
        new IdentityBuilder(typeof(SampleUser), context.ServiceCollection).AddDefaultTokenProviders();
        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));

        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        var account = new SampleUser { UserName = email, Email = email };
        string code;
        using (var seed = context.CreateScope())
        {
            var users = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            (await users.CreateAsync(account)).Succeeded.Should().BeTrue();
            code = await users.GenerateEmailConfirmationTokenAsync(account);
        }

        using var first = context.CreateScope();
        using var second = context.CreateScope();
        var firstUser = (await first.ServiceProvider.GetRequiredService<UserManager<SampleUser>>().FindByIdAsync(account.Id))!;
        var secondUser = (await second.ServiceProvider.GetRequiredService<UserManager<SampleUser>>().FindByIdAsync(account.Id))!;
        firstUser.EmailConfirmed.Should().BeFalse();
        secondUser.EmailConfirmed.Should().BeFalse();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<IdentityResult> ConfirmAsync(IServiceProvider services, SampleUser user)
        {
            var admins = services.GetRequiredService<IUserAdminRepository>();
            await start.Task;
            return await admins.ConfirmRegistrationAsync(user, code);
        }

        var firstAttempt = ConfirmAsync(first.ServiceProvider, firstUser);
        var secondAttempt = ConfirmAsync(second.ServiceProvider, secondUser);
        start.SetResult();
        var results = await Task.WhenAll(firstAttempt, secondAttempt);

        results.Should().ContainSingle(result => result.Succeeded);
        using var verify = context.CreateScope();
        var persisted = await verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>().FindByIdAsync(account.Id);
        persisted!.EmailConfirmed.Should().BeTrue();
        persisted.SecurityStamp.Should().NotBe(account.SecurityStamp);
    }

    [Theory]
    [DataInline]
    public async Task ConfirmRegistrationAsync_Should_Clear_Unconfirmed_Claims_Preserve_Roles_And_Reject_Already_Confirmed_User(
        DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        context.ServiceCollection.AddDataProtection().UseEphemeralDataProtectionProvider();
        new IdentityBuilder(typeof(SampleUser), context.ServiceCollection).AddDefaultTokenProviders();
        await PrivatePostgresDatabase.MigrateSampleAsync(context);

        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        string userId;
        string code;
        using (var seed = context.CreateScope())
        {
            var users = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var roles = seed.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            (await roles.CreateAsync(new IdentityRole(UserRoles.SystemAdmin))).Succeeded.Should().BeTrue();
            var account = new SampleUser { UserName = email, Email = email };
            (await users.CreateAsync(account)).Succeeded.Should().BeTrue();
            (await users.AddToRoleAsync(account, UserRoles.SystemAdmin)).Succeeded.Should().BeTrue();
            (await users.AddClaimAsync(account, new Claim(UserClaims.SwaggerAccess, "true"))).Succeeded.Should().BeTrue();
            userId = account.Id;
            code = await users.GenerateEmailConfirmationTokenAsync(account);
        }

        using (var confirm = context.CreateScope())
        {
            var users = confirm.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var admins = confirm.ServiceProvider.GetRequiredService<IUserAdminRepository>();
            var account = (await users.FindByIdAsync(userId))!;
            (await admins.ConfirmRegistrationAsync(account, code)).Succeeded.Should().BeTrue();
        }

        using var verify = context.CreateScope();
        var verifyUsers = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var verifyAdmins = verify.ServiceProvider.GetRequiredService<IUserAdminRepository>();
        var confirmed = (await verifyUsers.FindByIdAsync(userId))!;
        (await verifyUsers.IsEmailConfirmedAsync(confirmed)).Should().BeTrue();
        (await verifyUsers.IsInRoleAsync(confirmed, UserRoles.SystemAdmin)).Should().BeTrue();
        var claims = await verifyUsers.GetClaimsAsync(confirmed);
        claims.Should().NotContain(claim => claim.Type == UserClaims.SwaggerAccess);
        var generation = claims.Should().ContainSingle(claim => claim.Type == UserClaims.InitialAdminCredentialGeneration).Which.Value;
        (await verifyAdmins.IsCredentialCurrentAsync(confirmed, null)).Should().BeFalse();
        (await verifyAdmins.IsCredentialCurrentAsync(confirmed, generation)).Should().BeTrue();

        var freshToken = await verifyUsers.GenerateEmailConfirmationTokenAsync(confirmed);
        var repeatConfirm = await verifyAdmins.ConfirmRegistrationAsync(confirmed, freshToken);
        repeatConfirm.Succeeded.Should().BeFalse();
        repeatConfirm.Errors.Should().ContainSingle().Which.Code.Should().Be(nameof(IdentityErrorDescriber.InvalidToken));
        (await verifyAdmins.IsCredentialCurrentAsync(confirmed, generation)).Should().BeTrue();
    }

    [Theory]
    [DataInline]
    public async Task GetOrCreateInitialUserAsync_Should_Match_Existing_User_By_UserName_When_Email_Differs(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));

        var reservedAddress = CredentialsProvider.GenerateCredentials().EmailAddress;
        var otherEmail = CredentialsProvider.GenerateCredentials().EmailAddress;
        string existingId;
        using (var seed = context.CreateScope())
        {
            var users = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var existing = new SampleUser { UserName = reservedAddress, Email = otherEmail };
            (await users.CreateAsync(existing)).Succeeded.Should().BeTrue();
            existingId = existing.Id;
        }

        using var scope = context.CreateScope();
        var admins = scope.ServiceProvider.GetRequiredService<IUserAdminRepository>();
        var matched = await admins.GetOrCreateInitialUserAsync(reservedAddress);
        matched.Should().NotBeNull();
        matched!.Id.Should().Be(existingId);
        (await admins.IsInitialSetupCompleteAsync()).Should().BeFalse();
    }

    [Theory]
    [DataInline]
    public async Task ConfirmRegistrationAsync_Should_Roll_Back_Preserve_Legacy_Credentials_And_Reset_State_On_Invalid_Token(
        DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        context.ServiceCollection.AddDataProtection().UseEphemeralDataProtectionProvider();
        new IdentityBuilder(typeof(SampleUser), context.ServiceCollection).AddDefaultTokenProviders();
        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));

        var credentials = CredentialsProvider.GenerateCredentials();
        const string legacyPhone = "+15551234567";
        string userId;
        string initialStamp;
        using (var seed = context.CreateScope())
        {
            var users = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var account = new SampleUser
            {
                UserName = credentials.EmailAddress,
                Email = credentials.EmailAddress,
                PhoneNumber = legacyPhone,
                PhoneNumberConfirmed = true
            };
            (await users.CreateAsync(account, credentials.Password)).Succeeded.Should().BeTrue();
            (await users.ResetAuthenticatorKeyAsync(account)).Succeeded.Should().BeTrue();
            (await users.SetTwoFactorEnabledAsync(account, true)).Succeeded.Should().BeTrue();
            await users.GenerateNewTwoFactorRecoveryCodesAsync(account, 1);
            (await users.AddLoginAsync(account, new UserLoginInfo("legacy", Guid.NewGuid().ToString("N"), "Legacy"))).Succeeded.Should().BeTrue();
            (await users.AddClaimAsync(account, new Claim(UserClaims.SwaggerAccess, "true"))).Succeeded.Should().BeTrue();

            userId = account.Id;
            initialStamp = (await users.GetSecurityStampAsync(account))!;
        }

        using (var confirm = context.CreateScope())
        {
            var users = confirm.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var admins = confirm.ServiceProvider.GetRequiredService<IUserAdminRepository>();
            var db = confirm.ServiceProvider.GetRequiredService<SampleIdentityContext>();
            var account = (await users.FindByIdAsync(userId))!;
            await db.UserTokens.Where(token => token.UserId == userId).LoadAsync();
            await db.UserLogins.Where(login => login.UserId == userId).LoadAsync();
            await db.UserClaims.Where(claim => claim.UserId == userId).LoadAsync();
            db.ChangeTracker.Entries<IdentityUserToken<string>>().Where(entry => entry.Entity.UserId == userId).Should().NotBeEmpty();
            db.ChangeTracker.Entries<IdentityUserLogin<string>>().Where(entry => entry.Entity.UserId == userId).Should().NotBeEmpty();
            db.ChangeTracker.Entries<IdentityUserClaim<string>>().Where(entry => entry.Entity.UserId == userId).Should().NotBeEmpty();

            var failed = await admins.ConfirmRegistrationAsync(account, "invalid-token");

            failed.Succeeded.Should().BeFalse();
            failed.Errors.Should().ContainSingle().Which.Code.Should().Be(nameof(IdentityErrorDescriber.InvalidToken));
            db.Database.CurrentTransaction.Should().BeNull();
            db.Entry(account).State.Should().Be(EntityState.Unchanged);
            account.EmailConfirmed.Should().BeFalse();
            account.SecurityStamp.Should().Be(initialStamp);
            account.PhoneNumber.Should().Be(legacyPhone);
            account.PhoneNumberConfirmed.Should().BeTrue();
            account.TwoFactorEnabled.Should().BeTrue();
            db.ChangeTracker.Entries<IdentityUserToken<string>>().Where(entry => entry.Entity.UserId == userId).Should().BeEmpty();
            db.ChangeTracker.Entries<IdentityUserLogin<string>>().Where(entry => entry.Entity.UserId == userId).Should().BeEmpty();
            db.ChangeTracker.Entries<IdentityUserClaim<string>>().Where(entry => entry.Entity.UserId == userId).Should().BeEmpty();
            db.ChangeTracker.Entries<IdentityUserPasskey<string>>().Where(entry => entry.Entity.UserId == userId).Should().BeEmpty();
        }

        using var verify = context.CreateScope();
        var verifyUsers = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var verifyDb = verify.ServiceProvider.GetRequiredService<SampleIdentityContext>();
        var persisted = (await verifyUsers.FindByIdAsync(userId))!;
        (await verifyUsers.IsEmailConfirmedAsync(persisted)).Should().BeFalse();
        (await verifyUsers.GetSecurityStampAsync(persisted)).Should().Be(initialStamp);
        (await verifyUsers.CheckPasswordAsync(persisted, credentials.Password)).Should().BeTrue();
        (await verifyUsers.GetTwoFactorEnabledAsync(persisted)).Should().BeTrue();
        (await verifyUsers.GetPhoneNumberAsync(persisted)).Should().Be(legacyPhone);
        (await verifyUsers.IsPhoneNumberConfirmedAsync(persisted)).Should().BeTrue();
        (await verifyUsers.GetAuthenticatorKeyAsync(persisted)).Should().NotBeNullOrEmpty();
        (await verifyUsers.CountRecoveryCodesAsync(persisted)).Should().Be(1);
        (await verifyUsers.GetLoginsAsync(persisted)).Should().ContainSingle();
        (await verifyUsers.GetClaimsAsync(persisted)).Should()
            .ContainSingle(claim => claim.Type == UserClaims.SwaggerAccess && claim.Value == "true");
        (await verifyDb.UserClaims
            .Where(claim => claim.UserId == userId && claim.ClaimType == UserClaims.InitialAdminCredentialGeneration)
            .ToArrayAsync()).Should().BeEmpty();
    }
}
