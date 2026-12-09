using DRN.Framework.EntityFramework.Context;
using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Framework.SharedKernel.Domain;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Framework.EntityFramework;

public class DrnProtectedUserStoreTests
{
    private static AppSecuritySettings CreateSecuritySettings() =>
        new(new DrnAppFeatures { SeedKey = "UnitTestProtectedStoreSeed_1234567890!AaBb" });

    [Fact]
    public async Task DrnProtectedUserStore_Should_Validate_Arguments_Cancellation_And_Disposal()
    {
        using var db = new TestDrnIdentityContext(new DbContextOptionsBuilder<TestDrnIdentityContext>().Options);
        using var protector = new DrnIdentityMfaSecretProtector(CreateSecuritySettings());

        var nullProtector = () => new DrnProtectedUserStore<IdentityUser, IdentityRole, TestDrnIdentityContext, string>(db, null!);
        nullProtector.Should().Throw<ArgumentNullException>().WithParameterName("protector");

        using var store = new DrnProtectedUserStore<IdentityUser, IdentityRole, TestDrnIdentityContext, string>(db, protector);
        var user = new IdentityUser { Id = "user-1", UserName = "user@example.test" };
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await AssertStoreGuardsAsync(store, user, cts.Token);
    }

    [Fact]
    public async Task DrnProtectedUserOnlyStore_Should_Validate_Arguments_Cancellation_And_Disposal()
    {
        using var db = new TestDrnIdentityUserOnlyContext(new DbContextOptionsBuilder<TestDrnIdentityUserOnlyContext>().Options);
        using var protector = new DrnIdentityMfaSecretProtector(CreateSecuritySettings());

        var nullProtector = () => new DrnProtectedUserOnlyStore<IdentityUser, TestDrnIdentityUserOnlyContext, string>(db, null!);
        nullProtector.Should().Throw<ArgumentNullException>().WithParameterName("protector");

        using var store = new DrnProtectedUserOnlyStore<IdentityUser, TestDrnIdentityUserOnlyContext, string>(db, protector);
        var user = new IdentityUser { Id = "user-1", UserName = "user@example.test" };
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await AssertStoreGuardsAsync(store, user, cts.Token);
    }

    [Fact]
    public async Task RedeemCodeHelper_Should_Handle_Legacy_Protected_And_Mixed_Rows_Without_Double_Protecting()
    {
        using var protector = new DrnIdentityMfaSecretProtector(CreateSecuritySettings());
        const string userId = "user-1";
        var protectedA = protector.ProtectRecoveryCodes(userId, ["code-a"]).Single();
        var mixedRow = $"legacy-1;{protectedA};legacy-2";

        string[]? replaced = null;

        var redeemedLegacy = await DrnProtectedUserStoreHelper.RedeemCodeAsync(
            protector,
            userId,
            "legacy-1",
            () => Task.FromResult<string?>(mixedRow),
            codes =>
            {
                replaced = codes.ToArray();
                return Task.CompletedTask;
            },
            CancellationToken.None);

        redeemedLegacy.Should().BeTrue();
        replaced.Should().NotBeNull();
        replaced!.Should().HaveCount(2);
        replaced[0].Should().Be(protectedA);
        protector.IsProtectedRecoveryCode(replaced[1]).Should().BeTrue();
        protector.FindMatchingRecoveryCodeIndex(userId, replaced, "code-a").Should().Be(0);
        protector.FindMatchingRecoveryCodeIndex(userId, replaced, "legacy-2").Should().Be(1);
        protector.FindMatchingRecoveryCodeIndex(userId, replaced, "legacy-1").Should().Be(-1);

        string[]? mixedProtectedReplaced = null;
        var redeemedProtectedFromMixed = await DrnProtectedUserStoreHelper.RedeemCodeAsync(
            protector,
            userId,
            "code-a",
            () => Task.FromResult<string?>(mixedRow),
            codes =>
            {
                mixedProtectedReplaced = codes.ToArray();
                return Task.CompletedTask;
            },
            CancellationToken.None);

        redeemedProtectedFromMixed.Should().BeTrue();
        mixedProtectedReplaced.Should().NotBeNull();
        mixedProtectedReplaced!.Should().HaveCount(2);
        mixedProtectedReplaced.Should().AllSatisfy(entry => protector.IsProtectedRecoveryCode(entry).Should().BeTrue());
        protector.FindMatchingRecoveryCodeIndex(userId, mixedProtectedReplaced, "legacy-1").Should().Be(0);
        protector.FindMatchingRecoveryCodeIndex(userId, mixedProtectedReplaced, "legacy-2").Should().Be(1);

        string[]? pureLegacyReplaced = null;
        var pureLegacyResult = await DrnProtectedUserStoreHelper.RedeemCodeAsync(
            protector,
            userId,
            "legacy-1",
            () => Task.FromResult<string?>("legacy-1;;legacy-2;"),
            codes =>
            {
                pureLegacyReplaced = codes.ToArray();
                return Task.CompletedTask;
            },
            CancellationToken.None);

        pureLegacyResult.Should().BeTrue();
        pureLegacyReplaced.Should().ContainSingle();
        protector.IsProtectedRecoveryCode(pureLegacyReplaced![0]).Should().BeTrue();
        protector.FindMatchingRecoveryCodeIndex(userId, pureLegacyReplaced, "legacy-2").Should().Be(0);

        (await DrnProtectedUserStoreHelper.RedeemCodeAsync(
            protector, userId, "", () => Task.FromResult<string?>(protectedA), _ => Task.CompletedTask, CancellationToken.None))
            .Should().BeFalse();
        (await DrnProtectedUserStoreHelper.RedeemCodeAsync(
            protector, userId, new string('x', 65), () => Task.FromResult<string?>(protectedA), _ => Task.CompletedTask, CancellationToken.None))
            .Should().BeFalse();
    }

    [Fact]
    public async Task RedeemCodeHelper_Should_Remove_All_Duplicate_Matches_Across_Protected_And_Legacy_Entries()
    {
        using var protector = new DrnIdentityMfaSecretProtector(CreateSecuritySettings());
        const string userId = "user-1";
        var protectedA = protector.ProtectRecoveryCodes(userId, ["code-a"]).Single();
        var protectedB = protector.ProtectRecoveryCodes(userId, ["code-b"]).Single();

        string[]? protectedDuplicatesReplaced = null;
        var redeemedProtectedDuplicates = await DrnProtectedUserStoreHelper.RedeemCodeAsync(
            protector,
            userId,
            "code-a",
            () => Task.FromResult<string?>($"{protectedA};{protectedA};{protectedB}"),
            codes =>
            {
                protectedDuplicatesReplaced = codes.ToArray();
                return Task.CompletedTask;
            },
            CancellationToken.None);

        redeemedProtectedDuplicates.Should().BeTrue();
        protectedDuplicatesReplaced.Should().Equal(protectedB);

        string[]? legacyDuplicatesReplaced = null;
        var redeemedLegacyDuplicates = await DrnProtectedUserStoreHelper.RedeemCodeAsync(
            protector,
            userId,
            "legacy-1",
            () => Task.FromResult<string?>("legacy-1;legacy-1;legacy-2"),
            codes =>
            {
                legacyDuplicatesReplaced = codes.ToArray();
                return Task.CompletedTask;
            },
            CancellationToken.None);

        redeemedLegacyDuplicates.Should().BeTrue();
        legacyDuplicatesReplaced.Should().ContainSingle();
        protector.IsProtectedRecoveryCode(legacyDuplicatesReplaced![0]).Should().BeTrue();
        protector.FindMatchingRecoveryCodeIndex(userId, legacyDuplicatesReplaced, "legacy-2").Should().Be(0);
        protector.FindMatchingRecoveryCodeIndex(userId, legacyDuplicatesReplaced, "legacy-1").Should().Be(-1);

        string[]? crossFormatReplaced = null;
        var redeemedCrossFormat = await DrnProtectedUserStoreHelper.RedeemCodeAsync(
            protector,
            userId,
            "code-a",
            () => Task.FromResult<string?>($"{protectedA};code-a;{protectedB};legacy-2;code-a;{protectedA}"),
            codes =>
            {
                crossFormatReplaced = codes.ToArray();
                return Task.CompletedTask;
            },
            CancellationToken.None);

        redeemedCrossFormat.Should().BeTrue();
        crossFormatReplaced.Should().NotBeNull();
        crossFormatReplaced!.Should().HaveCount(2);
        crossFormatReplaced[0].Should().Be(protectedB);
        protector.IsProtectedRecoveryCode(crossFormatReplaced[1]).Should().BeTrue();
        protector.FindMatchingRecoveryCodeIndex(userId, crossFormatReplaced, "code-b").Should().Be(0);
        protector.FindMatchingRecoveryCodeIndex(userId, crossFormatReplaced, "legacy-2").Should().Be(1);
        protector.FindMatchingRecoveryCodeIndex(userId, crossFormatReplaced, "code-a").Should().Be(-1);

        (await DrnProtectedUserStoreHelper.RedeemCodeAsync(
            protector,
            userId,
            "code-a",
            () => Task.FromResult<string?>(string.Join(';', crossFormatReplaced)),
            _ => Task.CompletedTask,
            CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task RedeemCodeHelper_Should_Preserve_Oversized_Remaining_Legacy_Entries_Without_Failing_Redemption()
    {
        using var protector = new DrnIdentityMfaSecretProtector(CreateSecuritySettings());
        const string userId = "user-1";
        var oversizedLegacy = new string('z', 65);
        var protectedA = protector.ProtectRecoveryCodes(userId, ["code-a"]).Single();

        string[]? replacedFromLegacy = null;
        var redeemedFromLegacy = await DrnProtectedUserStoreHelper.RedeemCodeAsync(
            protector,
            userId,
            "legacy-valid",
            () => Task.FromResult<string?>($"legacy-valid;{oversizedLegacy};legacy-other"),
            codes =>
            {
                replacedFromLegacy = codes.ToArray();
                return Task.CompletedTask;
            },
            CancellationToken.None);

        redeemedFromLegacy.Should().BeTrue();
        replacedFromLegacy.Should().NotBeNull();
        replacedFromLegacy!.Should().HaveCount(2);
        replacedFromLegacy[0].Should().Be(oversizedLegacy);
        protector.IsProtectedRecoveryCode(replacedFromLegacy[1]).Should().BeTrue();
        protector.FindMatchingRecoveryCodeIndex(userId, replacedFromLegacy, "legacy-other").Should().Be(1);
        protector.FindMatchingRecoveryCodeIndex(userId, replacedFromLegacy, "legacy-valid").Should().Be(-1);

        string[]? replacedFromProtected = null;
        var redeemedFromProtected = await DrnProtectedUserStoreHelper.RedeemCodeAsync(
            protector,
            userId,
            "code-a",
            () => Task.FromResult<string?>($"{protectedA};{oversizedLegacy}"),
            codes =>
            {
                replacedFromProtected = codes.ToArray();
                return Task.CompletedTask;
            },
            CancellationToken.None);

        redeemedFromProtected.Should().BeTrue();
        replacedFromProtected.Should().Equal(oversizedLegacy);

        (await DrnProtectedUserStoreHelper.RedeemCodeAsync(
            protector,
            userId,
            oversizedLegacy,
            () => Task.FromResult<string?>(oversizedLegacy),
            _ => Task.CompletedTask,
            CancellationToken.None)).Should().BeFalse();

        var protectOversized = () => protector.ProtectRecoveryCodes(userId, [oversizedLegacy]);
        protectOversized.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void AddDrnEntityFrameworkStores_Should_Register_Role_And_UserOnly_Protected_Stores_And_Validate_Context_Types()
    {
        var addMethodConstraints = typeof(DrnIdentityEntityFrameworkBuilderExtensions)
            .GetMethod(nameof(DrnIdentityEntityFrameworkBuilderExtensions.AddDrnEntityFrameworkStores))!
            .GetGenericArguments()[0]
            .GetGenericParameterConstraints();
        addMethodConstraints.Should().Contain(typeof(DbContext)).And.Contain(typeof(IDrnContextIdentity));

        typeof(DrnProtectedUserStore<,,,>).GetGenericArguments()[2].GetGenericParameterConstraints()
            .Should().Contain(typeof(DbContext)).And.Contain(typeof(IDrnContextIdentity));
        typeof(DrnProtectedUserOnlyStore<,,>).GetGenericArguments()[1].GetGenericParameterConstraints()
            .Should().Contain(typeof(DbContext)).And.Contain(typeof(IDrnContextIdentity));

        var roleServices = new ServiceCollection();
        roleServices.AddIdentityCore<IdentityUser>()
            .AddRoles<IdentityRole>()
            .AddDrnEntityFrameworkStores<TestDrnIdentityContext>();

        roleServices.Should().Contain(d =>
            d.ServiceType == typeof(IIdentityMfaSecretProtector) &&
            d.ImplementationType == typeof(DrnIdentityMfaSecretProtector));
        roleServices.Should().Contain(d =>
            d.ServiceType == typeof(IUserStore<IdentityUser>) &&
            d.ImplementationType == typeof(DrnProtectedUserStore<IdentityUser, IdentityRole, TestDrnIdentityContext, string>));

        var drnRolelessServices = new ServiceCollection();
        drnRolelessServices.AddIdentityCore<IdentityUser>()
            .AddDrnEntityFrameworkStores<TestDrnIdentityContext>();

        drnRolelessServices.Should().Contain(d =>
            d.ServiceType == typeof(IUserStore<IdentityUser>) &&
            d.ImplementationType == typeof(DrnProtectedUserOnlyStore<IdentityUser, TestDrnIdentityContext, string>));

        var userOnlyServices = new ServiceCollection();
        userOnlyServices.AddIdentityCore<IdentityUser>()
            .AddDrnEntityFrameworkStores<TestDrnIdentityUserOnlyContext>();

        userOnlyServices.Should().Contain(d =>
            d.ServiceType == typeof(IUserStore<IdentityUser>) &&
            d.ImplementationType == typeof(DrnProtectedUserOnlyStore<IdentityUser, TestDrnIdentityUserOnlyContext, string>));

        var nonIdentityServices = new ServiceCollection();
        var nonIdentityAct = () => nonIdentityServices.AddIdentityCore<IdentityUser>()
            .AddDrnEntityFrameworkStores<TestNonIdentityDrnContext>();
        nonIdentityAct.Should().Throw<InvalidOperationException>();

        var userOnlyWithRolesServices = new ServiceCollection();
        var userOnlyWithRolesAct = () => userOnlyWithRolesServices.AddIdentityCore<IdentityUser>()
            .AddRoles<IdentityRole>()
            .AddDrnEntityFrameworkStores<TestDrnIdentityUserOnlyContext>();
        userOnlyWithRolesAct.Should().Throw<InvalidOperationException>();

        var mismatchedUserServices = new ServiceCollection();
        var mismatchedUserAct = () => mismatchedUserServices.AddIdentityCore<CustomIdentityUser>()
            .AddDrnEntityFrameworkStores<TestDrnIdentityContext>();
        mismatchedUserAct.Should().Throw<InvalidOperationException>();

        var mismatchedRoleServices = new ServiceCollection();
        var mismatchedRoleAct = () => mismatchedRoleServices.AddIdentityCore<IdentityUser>()
            .AddRoles<CustomIdentityRole>()
            .AddDrnEntityFrameworkStores<TestDrnIdentityContext>();
        mismatchedRoleAct.Should().Throw<InvalidOperationException>();

        using var roleProvider = roleServices.BuildServiceProvider();
        roleProvider.GetRequiredService<IOptions<IdentityOptions>>().Value.Stores.SchemaVersion
            .Should().Be(IdentitySchemaVersions.Version3);

        var downgradedServices = new ServiceCollection();
        downgradedServices.AddIdentityCore<IdentityUser>()
            .AddRoles<IdentityRole>()
            .AddDrnEntityFrameworkStores<TestDrnIdentityContext>();
        downgradedServices.PostConfigure<IdentityOptions>(options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version2);
        using var downgradedProvider = downgradedServices.BuildServiceProvider();
        var downgradedResolve = () => _ = downgradedProvider.GetRequiredService<IOptions<IdentityOptions>>().Value;
        downgradedResolve.Should().Throw<OptionsValidationException>()
            .WithMessage("*IdentitySchemaVersions.Version3*");

        var afterEfServices = new ServiceCollection();
        afterEfServices.AddSingleton<IAppSecuritySettings>(CreateSecuritySettings());
        afterEfServices.AddScoped(_ => new TestDrnIdentityContext(new DbContextOptionsBuilder<TestDrnIdentityContext>().Options));
        afterEfServices.AddIdentityCore<IdentityUser>()
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<TestDrnIdentityContext>()
            .AddDrnEntityFrameworkStores<TestDrnIdentityContext>();
        afterEfServices.Should().ContainSingle(d =>
            d.ServiceType == typeof(IUserStore<IdentityUser>) &&
            d.ImplementationType == typeof(DrnProtectedUserStore<IdentityUser, IdentityRole, TestDrnIdentityContext, string>));
        using (var afterEfProvider = afterEfServices.BuildServiceProvider())
        using (var afterEfScope = afterEfProvider.CreateScope())
        {
            afterEfScope.ServiceProvider.GetRequiredService<IUserStore<IdentityUser>>()
                .Should().BeOfType<DrnProtectedUserStore<IdentityUser, IdentityRole, TestDrnIdentityContext, string>>();
        }

        var afterEfUserOnlyServices = new ServiceCollection();
        afterEfUserOnlyServices.AddSingleton<IAppSecuritySettings>(CreateSecuritySettings());
        afterEfUserOnlyServices.AddScoped(_ => new TestDrnIdentityContext(new DbContextOptionsBuilder<TestDrnIdentityContext>().Options));
        afterEfUserOnlyServices.AddIdentityCore<IdentityUser>()
            .AddEntityFrameworkStores<TestDrnIdentityContext>()
            .AddDrnEntityFrameworkStores<TestDrnIdentityContext>();
        afterEfUserOnlyServices.Should().ContainSingle(d =>
            d.ServiceType == typeof(IUserStore<IdentityUser>) &&
            d.ImplementationType == typeof(DrnProtectedUserOnlyStore<IdentityUser, TestDrnIdentityContext, string>));
        using (var afterEfUserOnlyProvider = afterEfUserOnlyServices.BuildServiceProvider())
        using (var afterEfUserOnlyScope = afterEfUserOnlyProvider.CreateScope())
        {
            afterEfUserOnlyScope.ServiceProvider.GetRequiredService<IUserStore<IdentityUser>>()
                .Should().BeOfType<DrnProtectedUserOnlyStore<IdentityUser, TestDrnIdentityContext, string>>();
        }

        var customStoreServices = new ServiceCollection();
        var customStore = Substitute.For<IUserStore<IdentityUser>>();
        customStoreServices.AddSingleton(customStore);
        customStoreServices.AddIdentityCore<IdentityUser>()
            .AddRoles<IdentityRole>()
            .AddDrnEntityFrameworkStores<TestDrnIdentityContext>();
        customStoreServices.Should().ContainSingle(d =>
            d.ServiceType == typeof(IUserStore<IdentityUser>) &&
            ReferenceEquals(d.ImplementationInstance, customStore));

        var customDerivedStoreServices = new ServiceCollection();
        customDerivedStoreServices.AddScoped<IUserStore<IdentityUser>, CustomUserStore>();
        customDerivedStoreServices.AddIdentityCore<IdentityUser>()
            .AddRoles<IdentityRole>()
            .AddDrnEntityFrameworkStores<TestDrnIdentityContext>();
        customDerivedStoreServices.Should().ContainSingle(d =>
            d.ServiceType == typeof(IUserStore<IdentityUser>) &&
            d.ImplementationType == typeof(CustomUserStore));
    }

    [Fact]
    public void DrnContextIdentity_Should_Map_Current_Identity_Schema_Including_UserPasskeys_Without_Di()
    {
        var optionsBuilder = new DbContextOptionsBuilder<TestDrnIdentityContext>();
        DbContextConventions.UpdateDbContextOptionsBuilder<TestDrnIdentityContext>(optionsBuilder);
        using var context = new TestDrnIdentityContext(optionsBuilder.Options);

        var model = context.GetService<IDesignTimeModel>().Model;
        model.GetRelationalModel().Tables.Select(table => table.Name).Should().BeEquivalentTo(
            ["users", "user_tokens", "user_logins", "user_claims", "roles", "user_roles", "role_claims", "user_passkeys"]);
    }

    private static async Task AssertStoreGuardsAsync<TStore>(TStore store, IdentityUser user, CancellationToken canceledToken)
        where TStore : IUserAuthenticatorKeyStore<IdentityUser>, IUserTwoFactorRecoveryCodeStore<IdentityUser>, IDisposable
    {
        Func<Task> setNullUser = () => store.SetAuthenticatorKeyAsync(null!, "KEY", CancellationToken.None);
        await setNullUser.Should().ThrowAsync<ArgumentNullException>().WithParameterName("user");
        Func<Task> setNullKey = () => store.SetAuthenticatorKeyAsync(user, null!, CancellationToken.None);
        await setNullKey.Should().ThrowAsync<ArgumentNullException>().WithParameterName("key");
        Func<Task> setCanceled = () => store.SetAuthenticatorKeyAsync(user, "KEY", canceledToken);
        await setCanceled.Should().ThrowAsync<OperationCanceledException>();

        Func<Task> replaceNullUser = () => store.ReplaceCodesAsync(null!, ["code-1"], CancellationToken.None);
        await replaceNullUser.Should().ThrowAsync<ArgumentNullException>().WithParameterName("user");
        Func<Task> replaceNullCodes = () => store.ReplaceCodesAsync(user, null!, CancellationToken.None);
        await replaceNullCodes.Should().ThrowAsync<ArgumentNullException>().WithParameterName("recoveryCodes");
        Func<Task> replaceCanceled = () => store.ReplaceCodesAsync(user, ["code-1"], canceledToken);
        await replaceCanceled.Should().ThrowAsync<OperationCanceledException>();

        Func<Task> redeemNullUser = () => store.RedeemCodeAsync(null!, "code-1", CancellationToken.None);
        await redeemNullUser.Should().ThrowAsync<ArgumentNullException>().WithParameterName("user");
        Func<Task> redeemNullCode = () => store.RedeemCodeAsync(user, null!, CancellationToken.None);
        await redeemNullCode.Should().ThrowAsync<ArgumentNullException>().WithParameterName("code");
        Func<Task> redeemCanceled = () => store.RedeemCodeAsync(user, "code-1", canceledToken);
        await redeemCanceled.Should().ThrowAsync<OperationCanceledException>();

        (await store.RedeemCodeAsync(user, "", CancellationToken.None)).Should().BeFalse();
        (await store.RedeemCodeAsync(user, new string('a', 65), CancellationToken.None)).Should().BeFalse();

        store.Dispose();
        Func<Task> setDisposed = () => store.SetAuthenticatorKeyAsync(user, "KEY", CancellationToken.None);
        await setDisposed.Should().ThrowAsync<ObjectDisposedException>();
        Func<Task> replaceDisposed = () => store.ReplaceCodesAsync(user, ["code-1"], CancellationToken.None);
        await replaceDisposed.Should().ThrowAsync<ObjectDisposedException>();
        Func<Task> redeemDisposed = () => store.RedeemCodeAsync(user, "code-1", CancellationToken.None);
        await redeemDisposed.Should().ThrowAsync<ObjectDisposedException>();
    }

    private sealed class TestDrnIdentityContext : DrnContextIdentity<TestDrnIdentityContext, IdentityUser>
    {
        public TestDrnIdentityContext(DbContextOptions<TestDrnIdentityContext> options) : base(options) { }
        public TestDrnIdentityContext() : base(null) { }
    }

    private sealed class TestDrnIdentityUserOnlyContext(DbContextOptions<TestDrnIdentityUserOnlyContext> options)
        : IdentityUserContext<IdentityUser, string>(options), IDrnContextIdentity
    {
        public DbSet<TEntity> GetEntities<TEntity>() where TEntity : SourceKnownEntity => Set<TEntity>();
        public void ConfigureDesignTimeServices(IServiceCollection serviceCollection) { }
    }

    private sealed class TestNonIdentityDrnContext(DbContextOptions<TestNonIdentityDrnContext> options)
        : DbContext(options), IDrnContextIdentity
    {
        public DbSet<TEntity> GetEntities<TEntity>() where TEntity : SourceKnownEntity => Set<TEntity>();
        public void ConfigureDesignTimeServices(IServiceCollection serviceCollection) { }
    }

    private sealed class CustomIdentityUser : IdentityUser;

    private sealed class CustomIdentityRole : IdentityRole;

    private sealed class CustomUserStore(TestDrnIdentityContext context, IdentityErrorDescriber? describer = null)
        : UserStore<IdentityUser, IdentityRole, TestDrnIdentityContext, string>(context, describer);
}
