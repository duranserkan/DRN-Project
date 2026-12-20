using System.Security.Cryptography;
using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Sample.Domain.SampleIdentity.Users;
using Sample.Infra;
using Sample.Infra.Databases.SampleIdentity;

namespace DRN.Test.Integration.Tests.Sample.Infra;

public class SampleIdentityStoreTests
{
    [Theory]
    [DataInline]
    public async Task Registration_Should_Reject_Email_As_Id_And_Keep_The_Guid_For_Email_Lookups(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));
        using var scope = context.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        var rejected = await users.CreateAsync(new SampleUser { Id = email, UserName = email, Email = email });
        rejected.Succeeded.Should().BeFalse();
        rejected.Errors.Should().ContainSingle().Which.Code.Should().Be("InvalidUserId");

        var account = new SampleUser { UserName = email, Email = email };
        var id = account.Id;
        Guid.TryParse(id, out _).Should().BeTrue();
        (await users.CreateAsync(account)).Succeeded.Should().BeTrue();

        using var verify = context.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        (await persisted.FindByIdAsync(email)).Should().BeNull();
        (await persisted.FindByEmailAsync(email))!.Id.Should().Be(id);
        (await persisted.FindByNameAsync(email))!.Id.Should().Be(id);
    }

    [Theory]
    [DataInline]
    public async Task Store_Should_Reject_Duplicate_Normalized_Email_Even_With_A_Different_UserName(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));
        using var scope = context.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var store = scope.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>();
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        var first = new SampleUser { UserName = email, Email = email };
        (await users.CreateAsync(first)).Succeeded.Should().BeTrue();

        // Bypass manager validation to exercise a conflict at commit time.
        var other = new SampleUser
        {
            UserName = "other", NormalizedUserName = users.NormalizeName("other"),
            Email = email, NormalizedEmail = first.NormalizedEmail
        };
        var result = await store.CreateAsync(other, CancellationToken.None);
        result.Errors.Should().ContainSingle(error => error.Code == nameof(IdentityErrorDescriber.DuplicateEmail));
        (await users.FindByEmailAsync(email))!.Id.Should().Be(first.Id);
    }

    [Theory]
    [DataInline]
    public async Task Concurrent_Redemption_Should_Consume_One_Recovery_Code_Exactly_Once(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));
        using var first = context.CreateScope();
        using var second = context.CreateScope();
        var users = first.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var otherUsers = second.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        var user = new SampleUser { UserName = email, Email = email };
        (await users.CreateAsync(user)).Succeeded.Should().BeTrue();
        var code = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        var other = (await otherUsers.FindByIdAsync(user.Id))!;
        (await otherUsers.CountRecoveryCodesAsync(other)).Should().Be(1);
        var results = await Task.WhenAll(users.RedeemTwoFactorRecoveryCodeAsync(user, code),
            otherUsers.RedeemTwoFactorRecoveryCodeAsync(other, code));
        results.Should().ContainSingle(result => result.Succeeded);
        using var verify = context.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        (await persisted.CountRecoveryCodesAsync((await persisted.FindByIdAsync(user.Id))!)).Should().Be(0);
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Only_Protected_Recovery_Codes_Should_Be_Usable(DrnTestContext context, bool injectPlaintext)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));
        using var scope = context.CreateScope();
        scope.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>()
            .Should().BeOfType<DrnProtectedUserStore<SampleUser, IdentityRole, SampleIdentityContext, string>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var db = scope.ServiceProvider.GetRequiredService<SampleIdentityContext>();
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        var user = new SampleUser { UserName = email, Email = email };
        (await users.CreateAsync(user)).Succeeded.Should().BeTrue();
        (await users.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
        var key = (await users.GetAuthenticatorKeyAsync(user))!;
        var codes = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 2))!.ToArray();
        if (injectPlaintext)
        {
            (await users.SetAuthenticationTokenAsync(user, "[AspNetUserStore]", "RecoveryCodes", string.Join(';', codes))).Succeeded.Should().BeTrue();
            (await users.CountRecoveryCodesAsync(user)).Should().Be(0);
            (await users.RedeemTwoFactorRecoveryCodeAsync(user, codes[0])).Succeeded.Should().BeFalse();
            codes = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 2))!.ToArray();
        }
        (await users.GetAuthenticatorKeyAsync(user)).Should().Be(key);
        var trackedKey = db.ChangeTracker.Entries<IdentityUserToken<string>>()
            .Single(entry => entry.Entity.Name == "AuthenticatorKey");
        trackedKey.State.Should().Be(EntityState.Unchanged);
        trackedKey.Entity.Value.Should().StartWith("ae1:").And.NotBe(key);

        (await users.RedeemTwoFactorRecoveryCodeAsync(user, new string('a', 65))).Succeeded.Should().BeFalse();
        (await users.CountRecoveryCodesAsync(user)).Should().Be(2);
        (await users.RedeemTwoFactorRecoveryCodeAsync(user, codes[0])).Succeeded.Should().BeTrue();
        (await users.RedeemTwoFactorRecoveryCodeAsync(user, codes[0])).Succeeded.Should().BeFalse();
        var tokens = await db.UserTokens.AsNoTracking().Where(t => t.UserId == user.Id).ToDictionaryAsync(t => t.Name);
        tokens["AuthenticatorKey"].Value.Should().StartWith("ae1:").And.NotBe(key);
        tokens["RecoveryCodes"].Value.Should().StartWith("mac1:").And.NotContain(codes[1]);

        var otherEmail = CredentialsProvider.GenerateCredentials().EmailAddress;
        var otherUser = new SampleUser { UserName = otherEmail, Email = otherEmail };
        (await users.CreateAsync(otherUser)).Succeeded.Should().BeTrue();
        (await users.SetAuthenticationTokenAsync(otherUser, "[AspNetUserStore]", "RecoveryCodes", tokens["RecoveryCodes"].Value!)).Succeeded.Should().BeTrue();
        (await users.RedeemTwoFactorRecoveryCodeAsync(otherUser, codes[1])).Succeeded.Should().BeFalse();
        (await users.SetAuthenticationTokenAsync(otherUser, "[AspNetUserStore]", "AuthenticatorKey", tokens["AuthenticatorKey"].Value!)).Succeeded.Should().BeTrue();
        Func<Task> crossUserRead = () => users.GetAuthenticatorKeyAsync(otherUser);
        await crossUserRead.Should().ThrowAsync<CryptographicException>();

        (await users.CountRecoveryCodesAsync(user)).Should().Be(1);
        (await users.RedeemTwoFactorRecoveryCodeAsync(user, codes[1])).Succeeded.Should().BeTrue();
        (await users.CountRecoveryCodesAsync(user)).Should().Be(0);
        (await users.RedeemTwoFactorRecoveryCodeAsync(user, codes[1])).Succeeded.Should().BeFalse();

        (await users.SetAuthenticationTokenAsync(user, "[AspNetUserStore]", "RecoveryCodes", "mac1:not!base64;mac1:not-base64;short")).Succeeded.Should().BeTrue();
        (await users.CountRecoveryCodesAsync(user)).Should().Be(0);
        (await users.RedeemTwoFactorRecoveryCodeAsync(user, "any-code")).Succeeded.Should().BeFalse();
    }

    [Theory]
    [DataInline]
    public async Task Unprotected_Key_Should_Reject_Read_And_Allow_Explicit_Reset_With_Replay_Marker(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));
        string userId;
        const string legacyKey = "LEGACYPLAINTEXTKEY1234567890ABCD";

        using (var seedScope = context.CreateScope())
        {
            var seedUsers = seedScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var email = CredentialsProvider.GenerateCredentials().EmailAddress;
            var user = new SampleUser { UserName = email, Email = email };
            (await seedUsers.CreateAsync(user)).Succeeded.Should().BeTrue();
            (await seedUsers.SetAuthenticationTokenAsync(user, "[AspNetUserStore]", "AuthenticatorKey", legacyKey)).Succeeded.Should().BeTrue();
            (await seedUsers.SetAuthenticationTokenAsync(user, AuthenticatorReplay.Provider, AuthenticatorReplay.Name, "123")).Succeeded.Should().BeTrue();
            userId = user.Id;
        }

        using (var readScope = context.CreateScope())
        {
            var readUsers = readScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var readDb = readScope.ServiceProvider.GetRequiredService<SampleIdentityContext>();
            var user = (await readUsers.FindByIdAsync(userId))!;
            Func<Task> read = () => readUsers.GetAuthenticatorKeyAsync(user);
            await read.Should().ThrowAsync<CryptographicException>();
            readDb.ChangeTracker.HasChanges().Should().BeFalse();
            var stored = await readDb.UserTokens.AsNoTracking()
                .SingleAsync(token => token.UserId == userId && token.Name == "AuthenticatorKey");
            stored.Value.Should().Be(legacyKey);
        }

        string resetKey;
        using (var resetScope = context.CreateScope())
        {
            var resetUsers = resetScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var user = (await resetUsers.FindByIdAsync(userId))!;
            (await resetUsers.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
            resetKey = (await resetUsers.GetAuthenticatorKeyAsync(user))!;
            resetKey.Should().NotBe(legacyKey);
        }

        using var verifyScope = context.CreateScope();
        var verifyUsers = verifyScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<SampleIdentityContext>();
        var verifiedUser = (await verifyUsers.FindByIdAsync(userId))!;
        (await verifyUsers.GetAuthenticatorKeyAsync(verifiedUser)).Should().Be(resetKey);
        (await verifyUsers.GetAuthenticationTokenAsync(verifiedUser, AuthenticatorReplay.Provider, AuthenticatorReplay.Name)).Should().BeNull();
        var protectedRow = await verifyDb.UserTokens.AsNoTracking()
            .SingleAsync(token => token.UserId == userId && token.Name == "AuthenticatorKey");
        protectedRow.Value.Should().StartWith("ae1:").And.NotBe(resetKey).And.NotBe(legacyKey);
    }
}
