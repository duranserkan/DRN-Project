using DRN.Framework.EntityFramework.Context;
using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.SharedKernel.Domain;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.DataProtection;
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
    public async Task Standalone_Identity_Should_Resolve_Protected_Stores_And_Deny_Proof_Without_A_Database()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddSingleton<IAppSecuritySettings>(CreateSecuritySettings());
        services.AddSingleton(Substitute.For<IEmailSender<IdentityUser>>());
        services.AddScoped(_ => new TestDrnIdentityContext(new DbContextOptionsBuilder<TestDrnIdentityContext>().Options));
        services.AddIdentityCore<IdentityUser>().AddRoles<IdentityRole>().AddDrnEntityFrameworkStores<TestDrnIdentityContext>();
        services.AddDrnIdentity<IdentityUser>();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>();
        manager.Should().BeOfType<DrnSignInManager<IdentityUser>>();
        manager.UserManager.SupportsUserAuthenticatorKey.Should().BeTrue();
        scope.ServiceProvider.GetRequiredService<IUserStore<IdentityUser>>()
            .Should().BeOfType<DrnProtectedUserStore<IdentityUser, IdentityRole, TestDrnIdentityContext, string>>();
        var users = manager.UserManager;
        DrnAuthenticatorTokenProvider<IdentityUser>.IsConfigured(users.Options).Should().BeTrue();
        var account = new IdentityUser("offline") { LockoutEnabled = true };
        (await users.VerifyTwoFactorTokenAsync(account, users.Options.Tokens.AuthenticatorTokenProvider, "123456")).Should().BeFalse();
    }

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
    public async Task Recovery_Codes_Should_Reject_Plaintext_And_Remove_All_Copies_Of_A_Redeemed_Code()
    {
        using var protector = new DrnIdentityMfaSecretProtector(CreateSecuritySettings());
        const string userId = "user-1";
        var codes = protector.ProtectRecoveryCodes(userId, ["code-a", "code-b"]);
        string? stored = "legacy-1;legacy-2";
        var writes = 0;
        var user = new IdentityUser { Id = userId };
        var store = Substitute.For<IUserAuthenticationTokenStore<IdentityUser>>();
        store.GetTokenAsync(user, "[AspNetUserStore]", "RecoveryCodes", CancellationToken.None).Returns(_ => stored);

        Task<int> CountAsync() => DrnProtectedUserStoreHelper.CountCodesAsync(store, user, protector, CancellationToken.None);
        Task<bool> RedeemAsync(string code) => DrnProtectedUserStoreHelper.RedeemCodeAsync(
            store, user, protector, userId, code, (_, remaining, _) =>
            {
                stored = string.Join(';', remaining);
                writes++;
                return Task.CompletedTask;
            }, CancellationToken.None);

        (await CountAsync()).Should().Be(0);
        (await RedeemAsync("legacy-1")).Should().BeFalse();
        stored = $"legacy-1;{codes[0]};mac1:invalid;{codes[1]};{codes[0]}";
        (await CountAsync()).Should().Be(2);
        (await RedeemAsync("legacy-1")).Should().BeFalse();
        (await RedeemAsync("wrong-code")).Should().BeFalse();
        writes.Should().Be(0);

        (await RedeemAsync("code-a")).Should().BeTrue();
        stored.Should().Be(codes[1]);
        (await RedeemAsync("code-a")).Should().BeFalse();
        (await RedeemAsync("code-b")).Should().BeTrue();
        stored.Should().BeEmpty();
        writes.Should().Be(2);
    }

    [Fact]
    public async Task Disabled_Change_Detection_Should_Not_Let_Unrelated_Edits_Enter_An_Attempt()
    {
        var options = new DbContextOptionsBuilder<TestDrnIdentityContext>();
        DbContextConventions.UpdateDbContextOptionsBuilder<TestDrnIdentityContext>(options);
        using var db = new TestDrnIdentityContext(options.Options);
        var attempt = new IdentityAttempt<IdentityUser, string>(db);
        var other = new IdentityUser("other");
        db.Attach(other);
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        other.AccessFailedCount++;

        var verify = () => attempt.ExecuteAsync(new IdentityUser("alice"), () => Task.FromResult(true), TestContext.Current.CancellationToken);

        await verify.Should().ThrowAsync<InvalidOperationException>().WithMessage("*clean relational unit of work*");
        db.Entry(other).State.Should().Be(EntityState.Modified);
        db.ChangeTracker.AutoDetectChangesEnabled.Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public void Replay_Update_Should_Require_An_Unchanged_Tracked_Account_And_Only_Its_Marker(bool autoDetect)
    {
        var options = new DbContextOptionsBuilder<TestDrnIdentityContext>();
        DbContextConventions.UpdateDbContextOptionsBuilder<TestDrnIdentityContext>(options);
        using var db = new TestDrnIdentityContext(options.Options);
        db.ChangeTracker.AutoDetectChangesEnabled = autoDetect;
        var user = new IdentityUser("alice");
        var marker = new IdentityUserToken<string>
        {
            UserId = user.Id, LoginProvider = AuthenticatorReplay.Provider, Name = AuthenticatorReplay.Name, Value = "100:4"
        };
        bool OnlyReplay() => DrnProtectedUserStoreHelper.HasOnlyReplayChange(db, user);

        db.Add(marker);
        OnlyReplay().Should().BeFalse();
        db.Attach(user);
        OnlyReplay().Should().BeTrue();
        new IdentityAttempt<IdentityUser, string>(db).CanSaveReplay(user).Should().BeFalse();
        db.ChangeTracker.AcceptAllChanges();
        OnlyReplay().Should().BeFalse();
        marker.Value = null;
        OnlyReplay().Should().BeFalse();
        marker.Value = "101:6";
        OnlyReplay().Should().BeTrue();
        user.AccessFailedCount++;
        OnlyReplay().Should().BeFalse();
        db.ChangeTracker.AcceptAllChanges();
        db.Remove(marker);
        OnlyReplay().Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit("other", AuthenticatorReplay.Provider, AuthenticatorReplay.Name)]
    [DataInlineUnit("alice", "other", AuthenticatorReplay.Name)]
    [DataInlineUnit("alice", AuthenticatorReplay.Provider, "other")]
    public void Replay_Update_Should_Reject_Other_Token_Writes_Alone_Or_Mixed_With_A_Marker(
        string userId, string provider, string name)
    {
        var options = new DbContextOptionsBuilder<TestDrnIdentityContext>();
        DbContextConventions.UpdateDbContextOptionsBuilder<TestDrnIdentityContext>(options);
        using var db = new TestDrnIdentityContext(options.Options);
        var user = new IdentityUser { Id = "alice" };
        db.Attach(user);
        db.Add(new IdentityUserToken<string> { UserId = userId, LoginProvider = provider, Name = name, Value = "value" });
        DrnProtectedUserStoreHelper.HasOnlyReplayChange(db, user).Should().BeFalse();

        db.Add(new IdentityUserToken<string>
        {
            UserId = user.Id, LoginProvider = AuthenticatorReplay.Provider, Name = AuthenticatorReplay.Name, Value = "100:4"
        });
        DrnProtectedUserStoreHelper.HasOnlyReplayChange(db, user).Should().BeFalse();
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
        await setNullUser.Should().ThrowAsync<ArgumentNullException>().WithParameterName(nameof(user));
        Func<Task> setNullKey = () => store.SetAuthenticatorKeyAsync(user, null!, CancellationToken.None);
        await setNullKey.Should().ThrowAsync<ArgumentNullException>().WithParameterName("key");
        Func<Task> setCanceled = () => store.SetAuthenticatorKeyAsync(user, "KEY", canceledToken);
        await setCanceled.Should().ThrowAsync<OperationCanceledException>();

        Func<Task> replaceNullUser = () => store.ReplaceCodesAsync(null!, ["code-1"], CancellationToken.None);
        await replaceNullUser.Should().ThrowAsync<ArgumentNullException>().WithParameterName(nameof(user));
        Func<Task> replaceNullCodes = () => store.ReplaceCodesAsync(user, null!, CancellationToken.None);
        await replaceNullCodes.Should().ThrowAsync<ArgumentNullException>().WithParameterName("recoveryCodes");
        Func<Task> replaceCanceled = () => store.ReplaceCodesAsync(user, ["code-1"], canceledToken);
        await replaceCanceled.Should().ThrowAsync<OperationCanceledException>();

        Func<Task> redeemNullUser = () => store.RedeemCodeAsync(null!, "code-1", CancellationToken.None);
        await redeemNullUser.Should().ThrowAsync<ArgumentNullException>().WithParameterName(nameof(user));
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
