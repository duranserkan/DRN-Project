using System.Security.Cryptography;
using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Data.Encodings;
using DRN.Framework.Utils.Logging;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.EntityFrameworkCore;
using Sample.Domain.SampleIdentity.Users;
using Sample.Infra.Databases.SampleIdentity;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public partial class FactorManagementTests
{
    [Theory]
    [DataInline]
    public async Task Proof_Must_Match_The_Account_And_Current_Key_And_Cannot_Survive_Storage_Failure(DrnTestContext context)
    {
        var clock = CreateClock();
        var app = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(clock)));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var users = services.GetRequiredService<UserManager<SampleUser>>();
        var database = services.GetRequiredService<SampleIdentityContext>();
        var (user, _, key) = await PageTestHelper.CreateMfaUserAsync(users);
        var (other, _, otherKey) = await PageTestHelper.CreateMfaUserAsync(users);
        var saved = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        var stamp = user.SecurityStamp;
        var management = await CreateControllerAsync(services, user);
        var provider = users.Options.Tokens.AuthenticatorTokenProvider;
        var foreign = TotpUtils.GenerateTotpCode(otherKey, clock.UtcNow);
        // Avoid accidentally choosing a valid six-digit collision for a negative case.
        while (TotpUtils.VerifyTotpCode(key, foreign, clock.UtcNow, 2))
        {
            clock.Advance(TimeSpan.FromSeconds(30));
            foreign = TotpUtils.GenerateTotpCode(otherKey, clock.UtcNow);
        }
        var at = clock.UtcNow.AddMinutes(-5);
        var expired = TotpUtils.GenerateTotpCode(key, at);
        while (TotpUtils.VerifyTotpCode(key, expired, clock.UtcNow, 2))
        {
            at = at.AddSeconds(-30);
            expired = TotpUtils.GenerateTotpCode(key, at);
        }
        foreach (var invalid in new[] { foreign, expired })
        {
            var denied = await management.TwoFactorAuth(new TwoFactorRequest { Enable = false, TwoFactorCode = invalid });
            denied.Should().BeOfType<ValidationProblem>();
        }
        (await users.VerifyTwoFactorTokenAsync(other, provider, foreign)).Should().BeTrue();
        var proof = TotpUtils.GenerateTotpCode(key, clock.UtcNow);
        var attemptedSave = false;
        void Interrupt(object? sender, Microsoft.EntityFrameworkCore.SavingChangesEventArgs args)
        {
            attemptedSave = true;
            FailWrite();
        }
        database.SavingChanges += Interrupt;
        var failed = await management.TwoFactorAuth(new TwoFactorRequest { ResetRecoveryCodes = true, TwoFactorCode = proof });
        failed.Should().BeOfType<ValidationProblem>();
        attemptedSave.Should().BeTrue();
        database.SavingChanges -= Interrupt;
        (await database.SaveChangesAsync()).Should().Be(0);

        using var verify = app.Services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var current = (await persisted.FindByIdAsync(user.Id))!;
        current.SecurityStamp.Should().Be(stamp);
        current.AccessFailedCount.Should().Be(2);
        current.TwoFactorEnabled.Should().BeTrue();
        ((await persisted.GetAuthenticatorKeyAsync(current)) == key).Should().BeTrue();
        (await persisted.RedeemTwoFactorRecoveryCodeAsync(current, saved)).Succeeded.Should().BeTrue();
        (await persisted.VerifyTwoFactorTokenAsync(current, provider, proof)).Should().BeTrue();
        (await persisted.VerifyTwoFactorTokenAsync(current, provider, proof)).Should().BeFalse();
    }

    [Theory]
    [DataInline]
    public async Task Read_Only_Attempt_Should_Refresh_Stale_State_Without_Rewriting_The_Account(DrnTestContext context)
    {
        var services = await CreateServicesAsync(context);
        using var first = services.CreateScope();
        var users = first.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, _, _) = await PageTestHelper.CreateMfaUserAsync(users);
        using var second = services.CreateScope();
        var writer = second.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var current = (await writer.FindByIdAsync(user.Id))!;
        (await writer.AccessFailedAsync(current)).Succeeded.Should().BeTrue();
        user.AccessFailedCount.Should().Be(0);

        var database = first.ServiceProvider.GetRequiredService<SampleIdentityContext>();
        var store = (IIdentityAttemptStore<SampleUser>)first.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>();
        var cancellation = TestContext.Current.CancellationToken;
        Task<long> ReadVersionAsync() => database.Database.SqlQuery<long>(
            $"SELECT xmin::text::bigint AS \"Value\" FROM sample_identity_context.users WHERE id = {user.Id}").SingleAsync(cancellation);

        var before = await ReadVersionAsync();
        var count = await store.ExecuteAttemptAsync(user, () => users.GetAccessFailedCountAsync(user), cancellation);
        count.Should().Be(1);
        user.ConcurrencyStamp.Should().Be(current.ConcurrencyStamp);
        (await ReadVersionAsync()).Should().Be(before);
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Accepted_Totp_Should_Only_Update_The_Marker_And_Concurrency_Stamp(DrnTestContext context, bool roleless)
    {
        var clock = CreateClock();
        var services = await CreateFactorServicesAsync(context, clock, roleless);
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var database = scope.ServiceProvider.GetRequiredService<SampleIdentityContext>();
        var (user, _, key) = await PageTestHelper.CreateMfaUserAsync(users);
        var stamp = user.SecurityStamp;
        using var staleScope = services.CreateScope();
        var writer = staleScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var stale = (await writer.FindByIdAsync(user.Id))!;
        var provider = users.Options.Tokens.AuthenticatorTokenProvider;
        var validator = Substitute.For<IUserValidator<SampleUser>>();
        validator.ValidateAsync(users, user).Returns(IdentityResult.Success);
        users.UserValidators.Add(validator);
        List<string[]> writes = [];
        void RecordWrite(object? sender, SavingChangesEventArgs args) =>
            writes.Add(database.Entry(user).Properties.Where(property => property.IsModified)
                .Select(property => property.Metadata.Name).ToArray());

        database.SavingChanges += RecordWrite;
        var firstCode = TotpUtils.GenerateTotpCode(key, clock.UtcNow);
        (await users.VerifyTwoFactorTokenAsync(user, provider, firstCode)).Should().BeTrue();
        var firstStamp = user.ConcurrencyStamp;
        firstStamp.Should().NotBeNullOrEmpty().And.NotBe(stale.ConcurrencyStamp);
        var firstMarker = await users.GetAuthenticationTokenAsync(user, AuthenticatorReplay.Provider, AuthenticatorReplay.Name);
        firstMarker.Should().NotBeNullOrEmpty();

        // Move beyond the entire drift window to exercise a marker update even if codes collide.
        clock.Advance(TimeSpan.FromMinutes(3));
        var nextCode = TotpUtils.GenerateTotpCode(key, clock.UtcNow);
        database.ChangeTracker.AutoDetectChangesEnabled = false;
        (await users.VerifyTwoFactorTokenAsync(user, provider, nextCode)).Should().BeTrue();
        database.ChangeTracker.AutoDetectChangesEnabled.Should().BeFalse();
        database.SavingChanges -= RecordWrite;
        await validator.Received(2).ValidateAsync(users, user);
        writes.Should().HaveCount(2);
        foreach (var properties in writes)
            properties.Should().Equal(nameof(SampleUser.ConcurrencyStamp));
        user.ConcurrencyStamp.Should().NotBeNullOrEmpty().And.NotBe(firstStamp);
        user.SecurityStamp.Should().Be(stamp);

        stale.PhoneNumberConfirmed = !user.PhoneNumberConfirmed;
        var conflict = await writer.UpdateAsync(stale);
        conflict.Errors.Should().ContainSingle().Which.Code.Should().Be(writer.ErrorDescriber.ConcurrencyFailure().Code);
        using var verify = services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var current = (await persisted.FindByIdAsync(user.Id))!;
        current.ConcurrencyStamp.Should().Be(user.ConcurrencyStamp);
        current.SecurityStamp.Should().Be(stamp);
        current.PhoneNumberConfirmed.Should().Be(user.PhoneNumberConfirmed);
        var marker = await persisted.GetAuthenticationTokenAsync(current, AuthenticatorReplay.Provider, AuthenticatorReplay.Name);
        marker.Should().NotBeNullOrEmpty().And.NotBe(firstMarker);
        (await persisted.VerifyTwoFactorTokenAsync(current, provider, nextCode)).Should().BeFalse();
        current.AccessFailedCount.Should().Be(1);
    }

    [Theory]
    [DataInline(false, false)]
    [DataInline(false, true)]
    [DataInline(true, false)]
    [DataInline(true, true)]
    public async Task Rejected_Replay_Write_Should_Roll_Back_And_Allow_Retry_With_Account_Changes(
        DrnTestContext context, bool roleless, bool conflict)
    {
        var clock = CreateClock();
        var services = await CreateFactorServicesAsync(context, clock, roleless);
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var database = scope.ServiceProvider.GetRequiredService<SampleIdentityContext>();
        var (user, _, key) = await PageTestHelper.CreateMfaUserAsync(users);
        var stamp = user.ConcurrencyStamp;
        var securityStamp = user.SecurityStamp;
        var provider = users.Options.Tokens.AuthenticatorTokenProvider;
        var code = TotpUtils.GenerateTotpCode(key, clock.UtcNow);
        var validator = Substitute.For<IUserValidator<SampleUser>>();
        var rowsChanged = 0;
        validator.ValidateAsync(users, user).Returns(async _ =>
        {
            if (!conflict) return IdentityResult.Failed(users.ErrorDescriber.DefaultError());
            // Change the database stamp under the same lock without updating EF's original value.
            rowsChanged = await database.Users.Where(account => account.Id == user.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(account => account.ConcurrencyStamp, "changed-under-lock"),
                    TestContext.Current.CancellationToken);
            return IdentityResult.Success;
        });
        users.UserValidators.Add(validator);

        (await users.VerifyTwoFactorTokenAsync(user, provider, code)).Should().BeFalse();
        await validator.Received(1).ValidateAsync(users, user);
        rowsChanged.Should().Be(conflict ? 1 : 0);
        (await database.SaveChangesAsync(TestContext.Current.CancellationToken)).Should().Be(0);

        using var verify = services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var current = (await persisted.FindByIdAsync(user.Id))!;
        current.ConcurrencyStamp.Should().Be(stamp);
        current.SecurityStamp.Should().Be(securityStamp);
        current.AccessFailedCount.Should().Be(0);
        (await persisted.GetAuthenticationTokenAsync(current, AuthenticatorReplay.Provider, AuthenticatorReplay.Name)).Should().BeNull();

        // A retry with a pending account change must save both changes through the normal store update.
        var store = (IIdentityAttemptStore<SampleUser>)verify.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>();
        var phoneConfirmed = !current.PhoneNumberConfirmed;
        var accepted = await store.ExecuteAttemptAsync(current, () =>
        {
            current.PhoneNumberConfirmed = phoneConfirmed;
            return persisted.VerifyTwoFactorTokenAsync(current, provider, code);
        }, TestContext.Current.CancellationToken);
        accepted.Should().BeTrue();
        using var check = services.CreateScope();
        var reader = check.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var updated = (await reader.FindByIdAsync(user.Id))!;
        updated.PhoneNumberConfirmed.Should().Be(phoneConfirmed);
        updated.ConcurrencyStamp.Should().NotBe(stamp);
        (await reader.GetAuthenticationTokenAsync(updated, AuthenticatorReplay.Provider, AuthenticatorReplay.Name)).Should().NotBeNullOrEmpty();
    }

    [Theory]
    [DataInline(false, " ")]
    [DataInline(true, "-")]
    public async Task Reprotecting_A_Legacy_Key_Should_Preserve_Spent_Steps_Until_Rotation(
        DrnTestContext context, bool roleless, string separator)
    {
        var clock = CreateClock();
        var services = await CreateFactorServicesAsync(context, clock, roleless);
        using var first = services.CreateScope();
        var users = first.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, _, _) = await PageTestHelper.CreateMfaUserAsync(users);
        var store = (IUserAuthenticatorKeyStore<SampleUser>)first.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>();
        var legacy = Base32Encoding.Encode(RandomNumberGenerator.GetBytes(21));
        const string loginProvider = DrnProtectedUserStoreHelper.InternalLoginProvider;
        (await users.SetAuthenticationTokenAsync(user, loginProvider, "AuthenticatorKey", legacy)).Succeeded.Should().BeTrue();
        var code = TotpUtils.GenerateTotpCode(legacy, clock.UtcNow);
        var provider = users.Options.Tokens.AuthenticatorTokenProvider;
        (await users.VerifyTwoFactorTokenAsync(user, provider, code.Insert(3, separator))).Should().BeTrue();
        var marker = await users.GetAuthenticationTokenAsync(user, AuthenticatorReplay.Provider, AuthenticatorReplay.Name);
        marker.Should().NotBeNullOrEmpty();

        var equivalent = legacy.TrimEnd('=').ToLowerInvariant();
        await store.SetAuthenticatorKeyAsync(user, equivalent, TestContext.Current.CancellationToken);
        (await users.UpdateAsync(user)).Succeeded.Should().BeTrue();
        using var verify = services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = (await persisted.FindByIdAsync(user.Id))!;
        var stored = await persisted.GetAuthenticationTokenAsync(account, loginProvider, "AuthenticatorKey");
        var protector = verify.ServiceProvider.GetRequiredService<IIdentityMfaSecretProtector>();
        protector.IsProtectedAuthenticatorKey(stored).Should().BeTrue();
        ((await persisted.GetAuthenticatorKeyAsync(account)) == equivalent).Should().BeTrue();
        (await persisted.GetAuthenticationTokenAsync(account, AuthenticatorReplay.Provider, AuthenticatorReplay.Name)).Should().Be(marker);

        // Compare against a protected key as well as a legacy plaintext key.
        var protectedStore = (IUserAuthenticatorKeyStore<SampleUser>)verify.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>();
        await protectedStore.SetAuthenticatorKeyAsync(account, legacy, TestContext.Current.CancellationToken);
        (await persisted.UpdateAsync(account)).Succeeded.Should().BeTrue();
        (await persisted.VerifyTwoFactorTokenAsync(account, provider, code)).Should().BeFalse();
        account.AccessFailedCount.Should().Be(1);
        var reprotected = await persisted.GetAuthenticationTokenAsync(account, loginProvider, "AuthenticatorKey");
        protector.IsProtectedAuthenticatorKey(reprotected).Should().BeTrue();
        ((await persisted.GetAuthenticatorKeyAsync(account)) == legacy).Should().BeTrue();
        (await persisted.GetAuthenticationTokenAsync(account, AuthenticatorReplay.Provider, AuthenticatorReplay.Name)).Should().Be(marker);

        (await persisted.ResetAuthenticatorKeyAsync(account)).Succeeded.Should().BeTrue();
        using var rotated = services.CreateScope();
        var after = rotated.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var current = (await after.FindByIdAsync(user.Id))!;
        (await after.GetAuthenticationTokenAsync(current, AuthenticatorReplay.Provider, AuthenticatorReplay.Name)).Should().BeNull();
        var replacement = (await after.GetAuthenticatorKeyAsync(current))!;
        (replacement == legacy).Should().BeFalse();
        (await after.VerifyTwoFactorTokenAsync(current, provider, TotpUtils.GenerateTotpCode(replacement, clock.UtcNow))).Should().BeTrue();
    }

    [Theory]
    [DataInline("corrupt")]
    [DataInline("60000001:4")]
    public async Task Unavailable_Replay_State_Should_Preserve_The_Account_Limit_Across_Verification_Paths(
        DrnTestContext context, string marker)
    {
        // Server step 60,000,000 is one step behind the valid future marker.
        var clock = CreateClock();
        var app = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(clock)));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var seed = app.Services.CreateScope();
        var users = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, credentials, key) = await PageTestHelper.CreateMfaUserAsync(users);
        var proof = TotpUtils.GenerateTotpCode(key, clock.UtcNow);
        (await users.SetAuthenticationTokenAsync(user, AuthenticatorReplay.Provider, AuthenticatorReplay.Name, marker)).Succeeded.Should().BeTrue();
        (await users.AccessFailedAsync(user)).Succeeded.Should().BeTrue();
        var version = user.ConcurrencyStamp;
        (await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, proof)).Should().BeFalse();

        using var management = app.Services.CreateScope();
        var manager = management.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var current = (await manager.FindByIdAsync(user.Id))!;
        current.AccessFailedCount.Should().Be(1);
        var controller = await CreateControllerAsync(management.ServiceProvider, current);
        var log = management.ServiceProvider.GetRequiredService<IScopedLog>();
        controller.HttpContext.Features.Set(log);
        var denied = await controller.TwoFactorAuth(new TwoFactorRequest { ResetRecoveryCodes = true, TwoFactorCode = proof });
        denied.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey("InvalidTwoFactorCode");
        log.EventReason.Should().Be("authenticator_verification_unavailable");

        using var login = app.Services.CreateScope();
        var signIn = login.ServiceProvider.GetRequiredService<SignInManager<SampleUser>>();
        signIn.Context = new DefaultHttpContext { RequestServices = login.ServiceProvider };
        var loginLog = login.ServiceProvider.GetRequiredService<IScopedLog>();
        signIn.Context.Features.Set(loginLog);
        var pending = (await signIn.UserManager.FindByIdAsync(user.Id))!;
        pending.AccessFailedCount.Should().Be(1);
        (await signIn.PasswordSignInAsync(pending, credentials.Password, false, true)).RequiresTwoFactor.Should().BeTrue();
        (await signIn.TwoFactorAuthenticatorSignInAsync(proof, false, false)).Succeeded.Should().BeFalse();
        loginLog.EventReason.Should().Be("verification_unavailable");

        using var verify = app.Services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = (await persisted.FindByIdAsync(user.Id))!;
        account.AccessFailedCount.Should().Be(1);
        account.LockoutEnd.Should().BeNull();
        account.ConcurrencyStamp.Should().Be(version);
        (await persisted.GetAuthenticationTokenAsync(account, AuthenticatorReplay.Provider, AuthenticatorReplay.Name)).Should().Be(marker);
    }
}
