using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Infra;
using Sample.Infra.Databases.SampleIdentity;

namespace DRN.Test.Integration.Tests.Sample.Infra;

public class UserProfileRepositoryTests
{
    [Theory]
    [DataInline]
    public async Task UpdateUserProfileAsync_Should_Preserve_Required_Confirmed_Phone_And_Allow_Slim_UI_Changes(
        DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        context.ServiceCollection.Configure<IdentityOptions>(options => options.SignIn.RequireConfirmedPhoneNumber = true);
        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));

        const string phone = "+15551234567";
        using var scope = context.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var repository = scope.ServiceProvider.GetRequiredService<IUserProfileRepository>();
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        var user = new SampleUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            PhoneNumber = phone,
            PhoneNumberConfirmed = true
        };
        (await users.CreateAsync(user)).Succeeded.Should().BeTrue();
        var securityStamp = user.SecurityStamp;

        foreach (var submitted in new string?[] { null, string.Empty, "+15559876543" })
        {
            var rejected = await repository.UpdateUserProfileAsync(
                new UserProfileModel { PhoneNumber = submitted, SlimUI = true }, user);
            rejected.IdentityResult.Succeeded.Should().BeFalse();
            rejected.IdentityResult.Errors.Should().ContainSingle().Which.Code.Should().Be("PhoneChangeRequiresVerification");
            rejected.RequiresNewSignIn.Should().BeFalse();
        }

        using var verifyScope = context.CreateScope();
        var verifyUsers = verifyScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var persisted = (await verifyUsers.FindByIdAsync(user.Id))!;
        persisted.PhoneNumber.Should().Be(phone);
        persisted.PhoneNumberConfirmed.Should().BeTrue();
        persisted.SecurityStamp.Should().Be(securityStamp);
        (await verifyUsers.GetClaimsAsync(persisted)).Should().NotContain(claim => claim.Type == UserClaims.SlimUI);

        var verifyRepository = verifyScope.ServiceProvider.GetRequiredService<IUserProfileRepository>();
        var updated = await verifyRepository.UpdateUserProfileAsync(
            new UserProfileModel { PhoneNumber = phone, SlimUI = true }, persisted);
        updated.IdentityResult.Succeeded.Should().BeTrue();
        updated.RequiresNewSignIn.Should().BeFalse();
        persisted.PhoneNumberConfirmed.Should().BeTrue();
        (await verifyUsers.GetClaimsAsync(persisted)).Should()
            .ContainSingle(claim => claim.Type == UserClaims.SlimUI && claim.Value == bool.TrueString);
    }

    [Theory]
    [DataInline]
    public async Task UpdateUserProfileAsync_Should_Persist_Claims_Normalize_Empty_Phone_And_Clear_Confirmation_Only_On_Change(
        DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));

        string userId;
        const string initialPhone = "+15551234567";
        const string updatedPhone = "+15559876543";

        using (var scope = context.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var repository = scope.ServiceProvider.GetRequiredService<IUserProfileRepository>();
            var email = CredentialsProvider.GenerateCredentials().EmailAddress;
            var user = new SampleUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                PhoneNumber = initialPhone,
                PhoneNumberConfirmed = true
            };
            (await users.CreateAsync(user)).Succeeded.Should().BeTrue();
            userId = user.Id;

            var unchanged = await repository.UpdateUserProfileAsync(
                new UserProfileModel { PhoneNumber = initialPhone, SlimUI = true }, user);
            unchanged.IdentityResult.Succeeded.Should().BeTrue();
            unchanged.RequiresNewSignIn.Should().BeFalse();
            unchanged.IdentityUser.PhoneNumber.Should().Be(initialPhone);
            unchanged.IdentityUser.PhoneNumberConfirmed.Should().BeTrue();
        }

        using (var unchangedVerifyScope = context.CreateScope())
        {
            var users = unchangedVerifyScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var repository = unchangedVerifyScope.ServiceProvider.GetRequiredService<IUserProfileRepository>();
            var persisted = (await users.FindByIdAsync(userId))!;
            persisted.PhoneNumber.Should().Be(initialPhone);
            persisted.PhoneNumberConfirmed.Should().BeTrue();
            (await users.GetClaimsAsync(persisted)).Should()
                .ContainSingle(claim => claim.Type == UserClaims.SlimUI && claim.Value == bool.TrueString);

            var changed = await repository.UpdateUserProfileAsync(
                new UserProfileModel { PhoneNumber = updatedPhone, SlimUI = false }, persisted);
            changed.IdentityResult.Succeeded.Should().BeTrue();
            changed.RequiresNewSignIn.Should().BeTrue();
            changed.IdentityUser.PhoneNumber.Should().Be(updatedPhone);
            changed.IdentityUser.PhoneNumberConfirmed.Should().BeFalse();
        }

        using (var changedVerifyScope = context.CreateScope())
        {
            var users = changedVerifyScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var repository = changedVerifyScope.ServiceProvider.GetRequiredService<IUserProfileRepository>();
            var persisted = (await users.FindByIdAsync(userId))!;
            persisted.PhoneNumber.Should().Be(updatedPhone);
            persisted.PhoneNumberConfirmed.Should().BeFalse();
            (await users.GetClaimsAsync(persisted)).Should()
                .ContainSingle(claim => claim.Type == UserClaims.SlimUI && claim.Value == bool.FalseString);

            persisted.PhoneNumberConfirmed = true;
            (await users.UpdateAsync(persisted)).Succeeded.Should().BeTrue();

            var clearedWithEmpty = await repository.UpdateUserProfileAsync(
                new UserProfileModel { PhoneNumber = string.Empty, SlimUI = false }, persisted);
            clearedWithEmpty.IdentityResult.Succeeded.Should().BeTrue();
            clearedWithEmpty.RequiresNewSignIn.Should().BeTrue();
            clearedWithEmpty.IdentityUser.PhoneNumber.Should().BeNull();
            clearedWithEmpty.IdentityUser.PhoneNumberConfirmed.Should().BeFalse();

            var nullMatchesEmpty = await repository.UpdateUserProfileAsync(
                new UserProfileModel { PhoneNumber = null, SlimUI = false }, persisted);
            nullMatchesEmpty.IdentityResult.Succeeded.Should().BeTrue();
            nullMatchesEmpty.RequiresNewSignIn.Should().BeFalse();
            nullMatchesEmpty.IdentityUser.PhoneNumber.Should().BeNull();
            nullMatchesEmpty.IdentityUser.PhoneNumberConfirmed.Should().BeFalse();
        }

        using var finalVerifyScope = context.CreateScope();
        var finalUsers = finalVerifyScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var finalUser = (await finalUsers.FindByIdAsync(userId))!;
        finalUser.PhoneNumber.Should().BeNull();
        finalUser.PhoneNumberConfirmed.Should().BeFalse();
        (await finalUsers.GetClaimsAsync(finalUser)).Should()
            .ContainSingle(claim => claim.Type == UserClaims.SlimUI && claim.Value == bool.FalseString);
    }

    [Theory]
    [DataInline]
    public async Task UpdateUserProfileAsync_Should_Roll_Back_Phone_Change_And_Reset_State_When_Claim_Update_Fails(
        DrnTestContext context)
    {
        const string initialPhone = "+15551234567";
        const string updatedPhone = "+15559876543";
        var failingClaims = Substitute.For<IUserClaimRepository>();
        failingClaims.UpdateSlimUiClaimAsync(Arg.Any<SampleUser>(), Arg.Any<bool>())
            .Returns(IdentityResult.Failed(new IdentityError { Code = "ClaimFailed", Description = "Claim update failed." }));

        context.ServiceCollection.AddSampleInfraServices();
        context.ServiceCollection.AddSingleton(failingClaims);
        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));

        string userId;
        using (var scope = context.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var repository = scope.ServiceProvider.GetRequiredService<IUserProfileRepository>();
            var email = CredentialsProvider.GenerateCredentials().EmailAddress;
            var user = new SampleUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                PhoneNumber = initialPhone,
                PhoneNumberConfirmed = true
            };
            (await users.CreateAsync(user)).Succeeded.Should().BeTrue();
            userId = user.Id;

            var failed = await repository.UpdateUserProfileAsync(
                new UserProfileModel { PhoneNumber = updatedPhone, SlimUI = true }, user);
            failed.IdentityResult.Succeeded.Should().BeFalse();
            failed.IdentityResult.Errors.Should().ContainSingle().Which.Code.Should().Be("ClaimFailed");
            failed.IdentityUser.PhoneNumber.Should().Be(initialPhone);
            failed.IdentityUser.PhoneNumberConfirmed.Should().BeTrue();
        }

        using var verifyScope = context.CreateScope();
        var verifyUsers = verifyScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var persisted = (await verifyUsers.FindByIdAsync(userId))!;
        persisted.PhoneNumber.Should().Be(initialPhone);
        persisted.PhoneNumberConfirmed.Should().BeTrue();
    }

    [Theory]
    [DataInline]
    public async Task UpdateUserProfileAsync_Should_Fail_When_Phone_Was_Updated_Concurrently(
        DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));

        const string initialPhone = "+15551234567";
        const string concurrentPhone = "+15559876543";
        string userId;

        using (var seedScope = context.CreateScope())
        {
            var users = seedScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var repository = seedScope.ServiceProvider.GetRequiredService<IUserProfileRepository>();
            var email = CredentialsProvider.GenerateCredentials().EmailAddress;
            var user = new SampleUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                PhoneNumber = initialPhone,
                PhoneNumberConfirmed = true
            };
            (await users.CreateAsync(user)).Succeeded.Should().BeTrue();
            userId = user.Id;

            var initialized = await repository.UpdateUserProfileAsync(
                new UserProfileModel { PhoneNumber = initialPhone, SlimUI = false }, user);
            initialized.IdentityResult.Succeeded.Should().BeTrue();
            initialized.IdentityUser.PhoneNumberConfirmed.Should().BeTrue();
        }

        using (var staleScope = context.CreateScope())
        {
            var staleUsers = staleScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var staleRepository = staleScope.ServiceProvider.GetRequiredService<IUserProfileRepository>();
            var staleUser = (await staleUsers.FindByIdAsync(userId))!;
            staleUser.PhoneNumber.Should().Be(initialPhone);

            using (var concurrentScope = context.CreateScope())
            {
                var concurrentUsers = concurrentScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
                var concurrentRepository = concurrentScope.ServiceProvider.GetRequiredService<IUserProfileRepository>();
                var concurrentUser = (await concurrentUsers.FindByIdAsync(userId))!;

                var concurrentUpdate = await concurrentRepository.UpdateUserProfileAsync(
                    new UserProfileModel { PhoneNumber = concurrentPhone, SlimUI = false }, concurrentUser);
                concurrentUpdate.IdentityResult.Succeeded.Should().BeTrue();
                concurrentUpdate.IdentityUser.PhoneNumber.Should().Be(concurrentPhone);
                concurrentUpdate.IdentityUser.PhoneNumberConfirmed.Should().BeFalse();
            }

            var staleUpdate = await staleRepository.UpdateUserProfileAsync(
                new UserProfileModel { PhoneNumber = initialPhone, SlimUI = false }, staleUser);
            staleUpdate.IdentityResult.Succeeded.Should().BeFalse();
            staleUpdate.IdentityResult.Errors.Should().ContainSingle().Which.Code
                .Should().Be(nameof(IdentityErrorDescriber.ConcurrencyFailure));
            staleUpdate.IdentityUser.PhoneNumber.Should().Be(concurrentPhone);
            staleUpdate.IdentityUser.PhoneNumberConfirmed.Should().BeFalse();
        }

        using var verifyScope = context.CreateScope();
        var verifyUsers = verifyScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var persisted = (await verifyUsers.FindByIdAsync(userId))!;
        persisted.PhoneNumber.Should().Be(concurrentPhone);
        persisted.PhoneNumberConfirmed.Should().BeFalse();
    }
}
