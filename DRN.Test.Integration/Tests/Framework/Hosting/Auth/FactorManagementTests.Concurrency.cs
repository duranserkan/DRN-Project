using System.Data.Common;
using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Sample.Domain.SampleIdentity.Users;
using Sample.Infra.Databases.SampleIdentity;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public partial class FactorManagementTests
{
    [Theory]
    [DataInline]
    public async Task Account_Lock_Should_Allow_Another_Account_In_An_Independent_Scope(DrnTestContext context)
    {
        var services = await CreateFactorServicesAsync(context, CreateClock(), roleless: false);
        using var first = services.CreateScope();
        using var second = services.CreateScope();
        var users = first.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var peers = second.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var store = (IIdentityAttemptStore<SampleUser>)first.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>();
        var otherStore = (IIdentityAttemptStore<SampleUser>)second.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>();
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        var otherEmail = CredentialsProvider.GenerateCredentials().EmailAddress;
        var user = new SampleUser { Email = email, UserName = email };
        var other = new SampleUser { Email = otherEmail, UserName = otherEmail };
        (await users.CreateAsync(user)).Succeeded.Should().BeTrue();
        (await peers.CreateAsync(other)).Succeeded.Should().BeTrue();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var database = first.ServiceProvider.GetRequiredService<SampleIdentityContext>().Database;
        var result = await store.ExecuteAttemptAsync(user, async () =>
        {
            var lockTimeout = await database.SqlQuery<int>(
                $"SELECT setting::int AS \"Value\" FROM pg_settings WHERE name = 'lock_timeout'").SingleAsync(timeout.Token);
            lockTimeout.Should().BeInRange(1, 2000);
            var nested = () => store.ExecuteAttemptAsync(other, () => Task.FromResult(true), timeout.Token);
            await nested.Should().ThrowAsync<InvalidOperationException>();
            return await otherStore.ExecuteAttemptAsync(other, () => peers.AccessFailedAsync(other), timeout.Token);
        }, timeout.Token);

        result.Succeeded.Should().BeTrue();
        using var verify = services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        (await persisted.FindByIdAsync(other.Id))!.AccessFailedCount.Should().Be(1);
        (await persisted.FindByIdAsync(user.Id))!.AccessFailedCount.Should().Be(0);
    }

    [Theory]
    [DataInline]
    public async Task Concurrent_Disable_And_Reset_Should_Persist_Only_The_Winning_Key(DrnTestContext context)
    {
        var gate = new AttemptGate();
        var services = await CreateFactorServicesAsync(context, CreateClock(), roleless: false, gate: gate);
        using var first = services.CreateScope();
        using var second = services.CreateScope();
        var users = first.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, _, key) = await PageTestHelper.CreateMfaUserAsync(users);
        var code = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        var stamp = user.SecurityStamp;
        // Both requests start from the same concurrency stamp in independent EF contexts.
        var other = (await second.ServiceProvider.GetRequiredService<UserManager<SampleUser>>().FindByIdAsync(user.Id))!;
        var disable = await CreateControllerAsync(first.ServiceProvider, user);
        var reset = await CreateControllerAsync(second.ServiceProvider, other);

        var proof = CurrentCode(services, key);
        var results = await gate.CompeteAsync(
            () => disable.TwoFactorAuth(new TwoFactorRequest { Enable = false, TwoFactorCode = proof }),
            () => reset.TwoFactorAuth(new TwoFactorRequest { ResetSharedKey = true, TwoFactorCode = proof }));

        var winner = results.OfType<Ok<TwoFactorResponse>>().Should().ContainSingle().Which.Value!;
        AssertUnavailable(results[1]);
        winner.SharedKey.Should().NotBeNullOrEmpty().And.NotBe(key);
        using var verify = services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = (await persisted.FindByIdAsync(user.Id))!;
        account.TwoFactorEnabled.Should().BeFalse();
        account.SecurityStamp.Should().NotBe(stamp);
        (await persisted.GetAuthenticatorKeyAsync(account)).Should().Be(winner.SharedKey);
        (await persisted.CountRecoveryCodesAsync(account)).Should().Be(0);
        (await persisted.RedeemTwoFactorRecoveryCodeAsync(account, code)).Succeeded.Should().BeFalse();
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task One_Host_Can_Consume_A_Code_And_A_New_Host_Must_Reject_It(DrnTestContext context, bool roleless)
    {
        var clock = CreateClock();
        var gate = new AttemptGate();
        var first = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                gate.Register(services);
            }));
        await context.ContainerContext.BindExternalDependenciesAsync();

        void ConfigurePeerStore(IServiceCollection services)
        {
            if (roleless)
                services.Replace(ServiceDescriptor.Scoped<IUserStore<SampleUser>,
                    DrnProtectedUserOnlyStore<SampleUser, SampleIdentityContext, string>>());
        }

        using var second = first.WithWebHostBuilder(builder => builder.ConfigureServices(ConfigurePeerStore));
        using var left = first.Services.CreateScope();
        using var right = second.Services.CreateScope();
        var users = left.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var competitors = right.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, _, key) = await PageTestHelper.CreateMfaUserAsync(users);
        var other = (await competitors.FindByIdAsync(user.Id))!;
        other.Should().NotBeSameAs(user);
        var code = TotpUtils.GenerateTotpCode(key, clock.UtcNow);
        var provider = users.Options.Tokens.AuthenticatorTokenProvider;
        var peerStore = right.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>();
        (peerStore is DrnProtectedUserOnlyStore<SampleUser, SampleIdentityContext, string>).Should().Be(roleless);
        var results = await gate.CompeteAsync(() => users.VerifyTwoFactorTokenAsync(user, provider, code),
            () => competitors.VerifyTwoFactorTokenAsync(other, provider, code));
        results.Should().Equal(true, false);

        using var restarted = first.WithWebHostBuilder(builder => builder.ConfigureServices(ConfigurePeerStore));
        using var verify = restarted.Services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var current = (await persisted.FindByIdAsync(user.Id))!;
        current.AccessFailedCount.Should().Be(1);
        current.SecurityStamp.Should().Be(user.SecurityStamp);
        (await persisted.VerifyTwoFactorTokenAsync(current, provider, code)).Should().BeFalse();
        current.AccessFailedCount.Should().Be(2);
        var marker = await persisted.GetAuthenticationTokenAsync(current, AuthenticatorReplay.Provider, AuthenticatorReplay.Name);
        marker.Should().NotBeNullOrEmpty();
        (await persisted.ResetAuthenticatorKeyAsync(current)).Succeeded.Should().BeTrue();
        (await persisted.GetAuthenticationTokenAsync(current, AuthenticatorReplay.Provider, AuthenticatorReplay.Name)).Should().BeNull();
        var replacement = (await persisted.GetAuthenticatorKeyAsync(current))!;
        var replacementCode = TotpUtils.GenerateTotpCode(replacement, clock.UtcNow);
        (await persisted.SetLockoutEnabledAsync(current, false)).Succeeded.Should().BeTrue();
        var failures = current.AccessFailedCount;
        var version = current.ConcurrencyStamp;
        (await persisted.VerifyTwoFactorTokenAsync(current, provider, replacementCode)).Should().BeFalse();
        (await persisted.FindByIdAsync(current.Id)).Should().BeSameAs(current);
        current.ConcurrencyStamp.Should().Be(version);
        current.AccessFailedCount.Should().Be(failures);
        (await persisted.GetAuthenticationTokenAsync(current, AuthenticatorReplay.Provider, AuthenticatorReplay.Name)).Should().BeNull();
        (await persisted.SetLockoutEnabledAsync(current, true)).Succeeded.Should().BeTrue();
        (await persisted.VerifyTwoFactorTokenAsync(current, provider, replacementCode)).Should().BeTrue();
    }

    [Theory]
    [DataInline]
    public async Task Account_Limits_Should_Serialize_Concurrent_Failures_And_Preserve_Proof_While_Locked(DrnTestContext context)
    {
        const int threshold = 4;
        var clock = CreateClock();
        var app = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            PageTestHelper.AddStubEmailTransport(services);
            services.AddSingleton<TimeProvider>(clock);
            services.PostConfigure<IdentityOptions>(options =>
            {
                options.Lockout.MaxFailedAccessAttempts = threshold;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromSeconds(10);
            });
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, _, key) = await PageTestHelper.CreateMfaUserAsync(users);
        var saved = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        var stamp = user.SecurityStamp;
        var proof = TotpUtils.GenerateTotpCode(key, clock.UtcNow);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var remaining = threshold;
        async Task RejectAsync()
        {
            using var requestScope = app.Services.CreateScope();
            var manager = requestScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var account = (await manager.FindByIdAsync(user.Id))!;
            var controller = await CreateControllerAsync(requestScope.ServiceProvider, account);
            if (Interlocked.Decrement(ref remaining) == 0) ready.SetResult();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var rejected = await controller.TwoFactorAuth(new TwoFactorRequest { ResetRecoveryCodes = true, TwoFactorCode = "abcdef" });
            rejected.Should().BeOfType<ValidationProblem>();
        }

        await Task.WhenAll(Enumerable.Range(0, threshold).Select(_ => RejectAsync()));
        using var check = app.Services.CreateScope();
        var persisted = check.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var locked = (await persisted.FindByIdAsync(user.Id))!;
        (await persisted.IsLockedOutAsync(locked)).Should().BeTrue();
        locked.LockoutEnd.Should().Be(clock.UtcNow.AddSeconds(10));
        locked.AccessFailedCount.Should().Be(0);
        locked.SecurityStamp.Should().Be(stamp);
        ((await persisted.GetAuthenticatorKeyAsync(locked)) == key).Should().BeTrue();
        (await persisted.CountRecoveryCodesAsync(locked)).Should().Be(1);
        var management = await CreateControllerAsync(check.ServiceProvider, locked);
        var request = new TwoFactorRequest { ResetRecoveryCodes = true, TwoFactorCode = proof };
        clock.Advance(TimeSpan.FromSeconds(2));
        (await management.TwoFactorAuth(request)).Should().BeOfType<ValidationProblem>();
        (await persisted.GetAuthenticationTokenAsync(locked, AuthenticatorReplay.Provider, AuthenticatorReplay.Name)).Should().BeNull();
        clock.Advance(TimeSpan.FromSeconds(9));
        (await management.TwoFactorAuth(request)).Should().BeOfType<Ok<TwoFactorResponse>>();
        (await persisted.RedeemTwoFactorRecoveryCodeAsync(locked, saved)).Succeeded.Should().BeFalse();
    }

    private sealed class AttemptGate : DbTransactionInterceptor
    {
        private readonly TaskCompletionSource _committing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _competing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;

        internal void Register(IServiceCollection services) =>
            services.ConfigureDbContext<SampleIdentityContext>(options => options.AddInterceptors(this, new LockObserver(this)));

        internal async Task<T[]> CompeteAsync<T>(Func<Task<T>> first, Func<Task<T>> second)
        {
            Interlocked.Exchange(ref _armed, 1);
            var pending = first();
            await _committing.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var results = await Task.WhenAll(pending, second()).WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            _competing.Task.IsCompletedSuccessfully.Should().BeTrue();
            return results;
        }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _armed, 0) == 0) return result;
            _committing.SetResult();
            await _competing.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            return result;
        }

        private sealed class LockObserver(AttemptGate gate) : DbCommandInterceptor
        {
            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                if (gate._committing.Task.IsCompleted && command.CommandText.Contains("FOR NO KEY UPDATE", StringComparison.Ordinal))
                    gate._competing.TrySetResult();
                return new(result);
            }
        }
    }
}
