using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Auth;

public partial class DrnSignInManagerTests
{
    [Theory]
    [DataInlineUnit("missing-store", false)]
    [DataInlineUnit("missing-store", true)]
    [DataInlineUnit("different-store", false)]
    [DataInlineUnit("different-store", true)]
    [DataInlineUnit("disabled-lockout", false)]
    [DataInlineUnit("disabled-lockout", true)]
    public async Task Unavailable_Authenticator_Should_Not_Charge_A_Guess_Or_Issue_A_Ticket(string fault, bool generic)
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Warning);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger, enableLockout: true,
            enablePasswordTwoFactor: fault != "missing-store", mismatchedProvider: fault == "different-store");
        fixture.User.LockoutEnabled = fault != "disabled-lockout";
        fixture.User.AccessFailedCount = 2;
        fixture.SetPendingTwoFactorUser();
        var users = fixture.Manager.UserManager;
        var name = users.Options.Tokens.AuthenticatorTokenProvider;
        users.RegisterTokenProvider(name, users.ServiceProvider.GetRequiredService<DrnAuthenticatorTokenProvider<IdentityUser>>());

        var result = generic
            ? await fixture.Manager.TwoFactorSignInAsync(name, "123456", false, false)
            : await fixture.Manager.TwoFactorAuthenticatorSignInAsync("123456", false, false);

        result.Succeeded.Should().BeFalse();
        result.IsLockedOut.Should().BeFalse();
        fixture.Committed.Should().BeFalse();
        fixture.User.AccessFailedCount.Should().Be(2);
        fixture.User.LockoutEnd.Should().BeNull();
        var store = (IUserLockoutStore<IdentityUser>)fixture.RecoveryStore;
        if (fault == "disabled-lockout")
            await ((IIdentityAttemptStore<IdentityUser>)store).Received(1)
                .ExecuteAttemptAsync(fixture.User, Arg.Any<Func<Task<bool>>>(), Arg.Any<CancellationToken>());
        await store.DidNotReceive().IncrementAccessFailedCountAsync(fixture.User, Arg.Any<CancellationToken>());
        await fixture.Authentication.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
        fixture.Manager.VerifiedSignIns.Should().Be(0);
        var entry = logger.ByEvent(HostingLogEvents.IdentitySignInFailed).Should().ContainSingle().Which;
        entry.Property("EventReason").Should().Be("verification_unavailable");
        entry.Property("AccessFailedCount").Should().BeNull();
        logger.ByEvent(HostingLogEvents.IdentityAccountLockedOut).Should().BeEmpty();
    }

    [Fact]
    public async Task Username_Only_Store_Should_Persist_Password_And_Unsupported_Recovery_Failures()
    {
        var store = Substitute.For<IUserPasswordStore<IdentityUser>, IUserLockoutStore<IdentityUser>, IUserTwoFactorStore<IdentityUser>>();
        var lockout = (IUserLockoutStore<IdentityUser>)store;
        var user = new IdentityUser("alice") { LockoutEnabled = true };
        store.GetUserIdAsync(user, Arg.Any<CancellationToken>()).Returns(user.Id);
        store.GetUserNameAsync(user, Arg.Any<CancellationToken>()).Returns(user.UserName);
        store.FindByNameAsync("ALICE", Arg.Any<CancellationToken>()).Returns(user);
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetPasswordHashAsync(user, Arg.Any<CancellationToken>()).Returns(new PasswordHasher<IdentityUser>().HashPassword(user, "Password!1"));
        store.UpdateAsync(user, Arg.Any<CancellationToken>()).Returns(IdentityResult.Success);
        lockout.GetLockoutEnabledAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        lockout.GetLockoutEndDateAsync(user, Arg.Any<CancellationToken>()).Returns(_ => user.LockoutEnd);
        lockout.IncrementAccessFailedCountAsync(user, Arg.Any<CancellationToken>()).Returns(_ => ++user.AccessFailedCount);
        lockout.When(s => s.SetLockoutEndDateAsync(user, Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>()))
            .Do(call => user.LockoutEnd = call.ArgAt<DateTimeOffset?>(1));

        var services = new ServiceCollection().AddLogging();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddDrnIdentityApiEndpoints<IdentityUser>(options => options.Lockout.MaxFailedAccessAttempts = 2);
        var authentication = Substitute.For<IAuthenticationService>();
        services.AddSingleton(authentication);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        manager.Context = http;
        var scheme = IdentityConstants.TwoFactorUserIdScheme;
        var pending = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, user.Id)], scheme));
        authentication.AuthenticateAsync(http, scheme).Returns(AuthenticateResult.Success(new AuthenticationTicket(pending, scheme)));

        (await manager.CheckPasswordSignInAsync(user, "Password!1", true)).Succeeded.Should().BeTrue();
        (await manager.CheckPasswordSignInAsync(user, "incorrect", true)).Succeeded.Should().BeFalse();
        user.AccessFailedCount.Should().Be(1);
        (await manager.TwoFactorRecoveryCodeSignInAsync("unavailable")).IsLockedOut.Should().BeTrue();
        (await manager.CheckPasswordSignInAsync(user, "Password!1", true)).IsLockedOut.Should().BeTrue();
        await store.Received(2).UpdateAsync(user, Arg.Any<CancellationToken>());
        await authentication.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
    }

    [Theory]
    [DataInlineUnit("authenticator", true)]
    [DataInlineUnit("authenticator", false)]
    [DataInlineUnit("provider", true)]
    [DataInlineUnit("provider", false)]
    [DataInlineUnit("recovery", true)]
    [DataInlineUnit("recovery", false)]
    public async Task TwoFactor_SignIn_Overloads_Should_Verify_Before_Building_The_Ticket(
        string mode, bool validFactor)
    {
        var config = new AuthenticationClaimConfig { Subject = new("uid"), Mfa = new("completed", "yes") };
        using var fixture = new SignInFixture(config, enablePasswordTwoFactor: true);
        fixture.Manager.OnVerified = _ => fixture.FactoryIdentity.AddClaim(new Claim(config.Roles.Type, "SystemAdmin"));
        fixture.SetPendingTwoFactorUser();

        var result = mode switch
        {
            "provider" => await fixture.Manager.TwoFactorSignInAsync("Email", validFactor ? "123456" : "000000", isPersistent: true, rememberClient: false),
            "recovery" => await fixture.Manager.TwoFactorRecoveryCodeSignInAsync(validFactor ? "valid-recovery" : "invalid-recovery"),
            _ => await fixture.Manager.TwoFactorAuthenticatorSignInAsync(validFactor ? "123456" : "000000", isPersistent: true, rememberClient: false)
        };

        result.Succeeded.Should().Be(validFactor);
        fixture.Manager.VerifiedSignIns.Should().Be(validFactor ? 1 : 0);
        if (!validFactor)
        {
            (fixture.Http.User.Identity?.IsAuthenticated ?? false).Should().BeFalse();
            fixture.ScopedUser.Authenticated.Should().BeFalse();
            await fixture.Authentication.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
            return;
        }

        MfaPrincipal.IsCompleted(fixture.Http.User, config).Should().BeTrue();
        fixture.ScopedUser.Principal.Should().BeSameAs(fixture.Http.User);
        fixture.ScopedUser.IsInRole("SystemAdmin").Should().BeTrue();
        fixture.Http.User.HasClaim(config.Roles.Type, "SystemAdmin").Should().BeTrue();
        await fixture.Authentication.Received(1).SignInAsync(fixture.Http, IdentityConstants.ApplicationScheme,
            Arg.Is<ClaimsPrincipal>(principal => principal.HasClaim(config.Roles.Type, "SystemAdmin") && principal.HasClaim("completed", "yes")),
            Arg.Any<AuthenticationProperties>());
    }

    [Theory]
    [DataInlineUnit(true, true)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(false, true)]
    public async Task Mandatory_Mfa_Should_Discover_Providers_Only_After_Password_Commit(bool enrolled, bool available)
    {
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, enablePasswordTwoFactor: true);
        var provider = fixture.ConfigurePasswordMfa(enforced: true);
        var user = fixture.User;
        var store = (IIdentityAttemptStore<IdentityUser>)fixture.RecoveryStore;
        ((IUserTwoFactorStore<IdentityUser>)store).GetTwoFactorEnabledAsync(user, Arg.Any<CancellationToken>()).Returns(enrolled);
        var users = fixture.Manager.UserManager;
        provider.CanGenerateTwoFactorTokenAsync(users, user).Returns(_ => fixture.Committed && available);

        var result = await fixture.Manager.PasswordSignInAsync(user, "Password!1", false, true);

        fixture.Committed.Should().BeTrue();
        result.RequiresTwoFactor.Should().Be(enrolled && available);
        result.IsNotAllowed.Should().Be(!enrolled || !available);
        result.Succeeded.Should().BeFalse();
        user.AccessFailedCount.Should().Be(2);
        await provider.Received(enrolled ? 1 : 0).CanGenerateTwoFactorTokenAsync(users, user);
        await fixture.Authentication.DidNotReceive().SignInAsync(fixture.Http, IdentityConstants.ApplicationScheme,
            Arg.Any<ClaimsPrincipal>(), Arg.Any<AuthenticationProperties?>());
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Mandatory_Mfa_Should_Fail_Closed_If_Password_Commit_Or_Provider_Discovery_Fails(bool failCommit)
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Warning);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger, enablePasswordTwoFactor: true);
        var provider = fixture.ConfigurePasswordMfa(enforced: true);
        var user = fixture.User;
        var users = fixture.Manager.UserManager;
        provider.CanGenerateTwoFactorTokenAsync(users, user).Returns(_ => Task.FromException<bool>(new InvalidOperationException()));
        fixture.FailCommit = failCommit;

        var result = await fixture.Manager.PasswordSignInAsync(user, "Password!1", false, true);

        result.Succeeded.Should().BeFalse();
        result.RequiresTwoFactor.Should().BeFalse();
        user.AccessFailedCount.Should().Be(2);
        await provider.Received(failCommit ? 0 : 1).CanGenerateTwoFactorTokenAsync(users, user);
        await fixture.Authentication.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
        logger.ByEvent(HostingLogEvents.IdentitySignInFailed).Should().ContainSingle().Which
            .Property("EventReason").Should().Be("verification_unavailable");
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Optional_Mfa_Should_Still_Use_Provider_Availability_For_Password_Lockout_Reset(bool available)
    {
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, enablePasswordTwoFactor: true);
        var provider = fixture.ConfigurePasswordMfa(enforced: false);
        provider.CanGenerateTwoFactorTokenAsync(fixture.Manager.UserManager, fixture.User).Returns(available);

        var result = await fixture.Manager.CheckPasswordSignInAsync(fixture.User, "Password!1", true);

        result.Succeeded.Should().BeTrue();
        fixture.User.AccessFailedCount.Should().Be(available ? 2 : 0);
        await provider.Received(1).CanGenerateTwoFactorTokenAsync(fixture.Manager.UserManager, fixture.User);
    }

    [Theory]
    [DataInlineUnit("Password")]
    [DataInlineUnit("Authenticator")]
    [DataInlineUnit("RecoveryCode")]
    public async Task SignIn_Should_Reject_A_Nested_Store_Attempt_Before_Issuing_Any_Ticket(string stage)
    {
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, enablePasswordTwoFactor: true);
        fixture.SetPendingTwoFactorUser();
        var store = (IIdentityAttemptStore<IdentityUser>)fixture.RecoveryStore;
        store.IsAttemptActive.Returns(true);

        var result = stage switch
        {
            "Password" => await fixture.Manager.PasswordSignInAsync(fixture.User, "Password!1", true, true),
            "Authenticator" => await fixture.Manager.TwoFactorAuthenticatorSignInAsync("123456", true, true),
            _ => await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery")
        };

        result.Succeeded.Should().BeFalse();
        result.RequiresTwoFactor.Should().BeFalse();
        fixture.Manager.VerifiedSignIns.Should().Be(0);
        await store.DidNotReceive().ExecuteAttemptAsync(fixture.User, Arg.Any<Func<Task<SignInResult>>>(), Arg.Any<CancellationToken>());
        await fixture.Authentication.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
        await fixture.RecoveryStore.DidNotReceiveWithAnyArgs().RedeemCodeAsync(default!, default!, default);
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Verified_Factor_Should_Not_Issue_A_Ticket_Or_Run_The_Hook_When_Commit_Fails(bool recovery)
    {
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, enablePasswordTwoFactor: true);
        fixture.SetPendingTwoFactorUser("external");
        fixture.FailCommit = true;

        var result = recovery
            ? await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery")
            : await fixture.Manager.TwoFactorAuthenticatorSignInAsync("123456", true, false);

        fixture.Decision!.Succeeded.Should().BeTrue();
        fixture.Committed.Should().BeFalse();
        result.Succeeded.Should().BeFalse();
        fixture.Manager.VerifiedSignIns.Should().Be(0);
        await fixture.Authentication.DidNotReceiveWithAnyArgs().SignOutAsync(default!, default, default);
        await fixture.Authentication.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
    }

    [Theory]
    [DataInlineUnit("Password", true)]
    [DataInlineUnit("Password", false)]
    [DataInlineUnit("Authenticator", true)]
    [DataInlineUnit("Authenticator", false)]
    [DataInlineUnit("RecoveryCode", true)]
    [DataInlineUnit("RecoveryCode", false)]
    public async Task Lockout_Should_Only_Be_Audited_After_Commit(string stage, bool failCommit)
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Warning);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger,
            configureOptions: options => options.Lockout.MaxFailedAccessAttempts = 1, enablePasswordTwoFactor: true);
        fixture.SetPendingTwoFactorUser();
        fixture.User.LockoutEnabled = true;
        var prematureAudit = false;
        fixture.FailCommit = failCommit;
        fixture.BeforeCommit = () => prematureAudit = logger.ByEvent(HostingLogEvents.IdentityAccountLockedOut).Length != 0;

        var result = stage switch
        {
            "Password" => await fixture.Manager.CheckPasswordSignInAsync(fixture.User, "incorrect", true),
            "Authenticator" => await fixture.Manager.TwoFactorAuthenticatorSignInAsync("000000", false, false),
            _ => await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("invalid-recovery")
        };

        fixture.Decision!.IsLockedOut.Should().BeTrue();
        prematureAudit.Should().BeFalse();
        result.IsLockedOut.Should().Be(!failCommit);
        fixture.Manager.LockoutCallbacks.Should().Be(stage == "RecoveryCode" && failCommit ? 0 : 1);
        logger.ByEvent(HostingLogEvents.IdentityAccountLockedOut).Should().HaveCount(failCommit ? 0 : 1);
        if (failCommit)
            logger.ByEvent(HostingLogEvents.IdentitySignInFailed).Should().ContainSingle().Which
                .Property("EventReason").Should().Be("verification_unavailable");
    }

    [Theory]
    [DataInlineUnit("Password", true)]
    [DataInlineUnit("Authenticator", true)]
    [DataInlineUnit("Email", true)]
    [DataInlineUnit("RecoveryCode", true)]
    [DataInlineUnit("Password", false)]
    [DataInlineUnit("Authenticator", false)]
    [DataInlineUnit("Email", false)]
    [DataInlineUnit("RecoveryCode", false)]
    public async Task Failed_Attempts_Should_Audit_Once_With_The_Verified_Outcome(string stage, bool failCommit)
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Warning);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger, enablePasswordTwoFactor: true);
        fixture.SetPendingTwoFactorUser();
        fixture.FailCommit = failCommit;

        var result = stage switch
        {
            "Password" => await fixture.Manager.CheckPasswordSignInAsync(fixture.User, "incorrect", true),
            "Authenticator" => await fixture.Manager.TwoFactorAuthenticatorSignInAsync("000000", false, false),
            "RecoveryCode" => await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("invalid-recovery"),
            _ => await fixture.Manager.TwoFactorSignInAsync(stage, "000000", false, false)
        };

        fixture.Decision.Should().NotBeNull();
        fixture.Committed.Should().Be(!failCommit);
        result.Succeeded.Should().BeFalse();
        var entry = logger.ByEvent(HostingLogEvents.IdentitySignInFailed).Should().ContainSingle().Which;
        entry.Property("SignInStage").Should().Be(stage);
        entry.Property("EventReason").Should().Be(failCommit ? "verification_unavailable" : "invalid_credentials");
        if (failCommit)
        {
            entry.Property("AccessFailedCount").Should().BeNull();
            logger.ByEvent(HostingLogEvents.IdentityRecovery).Should().BeEmpty();
        }
        await fixture.Authentication.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
    }

    private sealed class CountingPasswordHasher<TUser>(bool verifySucceeds = false) : IPasswordHasher<TUser> where TUser : class
    {
        internal int HashCalls { get; private set; }
        internal int VerifyCalls { get; private set; }
        internal TUser? LastHashedUser { get; private set; }

        public string HashPassword(TUser user, string password)
        {
            ArgumentNullException.ThrowIfNull(user);
            ArgumentNullException.ThrowIfNull(password);
            HashCalls++;
            LastHashedUser = user;
            return "dummy-hash";
        }

        public PasswordVerificationResult VerifyHashedPassword(TUser user, string hashedPassword, string providedPassword)
        {
            VerifyCalls++;
            return verifySucceeds ? PasswordVerificationResult.Success : PasswordVerificationResult.Failed;
        }
    }

    private sealed class NonDefaultCtorUser(string id)
    {
        public override string ToString() => id;
    }

    [Fact]
    public void Dummy_Hash_Should_Fall_Back_Only_For_Unknown_Users_And_Propagate_Cancellation()
    {
        var hasher = Substitute.For<IPasswordHasher<IdentityUser>>();
        Exception failure = new InvalidOperationException("A persisted account is required.");
        hasher.HashPassword(Arg.Any<IdentityUser>(), Arg.Any<string>())
            .Returns(_ => throw failure);
        using var services = new ServiceCollection().AddSingleton(hasher)
            .Configure<PasswordHasherOptions>(options => options.IterationCount = 1).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        Action missing = () => IdentityApiHelper.PerformMissingAccountCheck<IdentityUser>(http);
        Action known = () => IdentityApiHelper.PerformMissingAccountCheck(http, user: new IdentityUser());

        missing.Should().NotThrow();
        known.Should().Throw<InvalidOperationException>();
        failure = new OperationCanceledException();
        missing.Should().Throw<OperationCanceledException>();
    }

    [Fact]
    public void PerformMissingAccountCheck_Should_Validate_HttpContext_And_Use_Registered_PasswordHasher()
    {
        Action nullNonGeneric = () => IdentityApiHelper.PerformMissingAccountCheck(null!);
        Action nullGeneric = () => IdentityApiHelper.PerformMissingAccountCheck<IdentityUser>(null!);
        nullNonGeneric.Should().Throw<ArgumentNullException>();
        nullGeneric.Should().Throw<ArgumentNullException>();

        var hasher = new CountingPasswordHasher<IdentityUser>();
        using var services = new ServiceCollection().AddSingleton<IPasswordHasher<IdentityUser>>(hasher).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };

        IdentityApiHelper.PerformMissingAccountCheck<IdentityUser>(http);

        hasher.HashCalls.Should().Be(1);
        hasher.LastHashedUser.Should().NotBeNull();

        var strictHasher = new CountingPasswordHasher<NonDefaultCtorUser>();
        using var strictServices = new ServiceCollection()
            .AddSingleton<IPasswordHasher<NonDefaultCtorUser>>(strictHasher)
            .Configure<PasswordHasherOptions>(options => options.IterationCount = 1)
            .BuildServiceProvider();
        var strictHttp = new DefaultHttpContext { RequestServices = strictServices };

        Action fallback = () => IdentityApiHelper.PerformMissingAccountCheck<NonDefaultCtorUser>(strictHttp);
        fallback.Should().NotThrow();
        strictHasher.HashCalls.Should().Be(0);
    }

    [Theory]
    [DataInlineUnit("unknown-account", 1, 0)]
    [DataInlineUnit("not-allowed", 1, 0)]
    [DataInlineUnit("already-locked-out", 1, 0)]
    [DataInlineUnit("passwordless", 1, 0)]
    [DataInlineUnit("wrong-password", 0, 1)]
    [DataInlineUnit("valid-password", 0, 1)]
    public async Task Password_SignIn_Should_Run_Dummy_Hash_Only_When_No_Stored_Hash_Was_Verified(
        string scenario, int expectedDummyHashes, int expectedVerifications)
    {
        var hasher = new CountingPasswordHasher<IdentityUser>(verifySucceeds: scenario == "valid-password");
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, enableLockout: true,
            configureOptions: options => options.SignIn.RequireConfirmedAccount = scenario == "not-allowed",
            enablePasswordTwoFactor: true, passwordHasher: hasher);
        var passwordStore = (IUserPasswordStore<IdentityUser>)fixture.RecoveryStore;
        if (scenario == "not-allowed")
            fixture.Confirmation.IsConfirmedAsync(Arg.Any<UserManager<IdentityUser>>(), fixture.User).Returns(false);
        if (scenario == "already-locked-out")
            fixture.User.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(5);
        if (scenario == "passwordless")
        {
            passwordStore.GetPasswordHashAsync(fixture.User, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(null));
            passwordStore.HasPasswordAsync(fixture.User, Arg.Any<CancellationToken>()).Returns(false);
        }

        var result = scenario == "unknown-account"
            ? await fixture.Manager.PasswordSignInAsync("missing", "Password!1", isPersistent: false, lockoutOnFailure: true)
            : await fixture.Manager.CheckPasswordSignInAsync(fixture.User, "Password!1", lockoutOnFailure: true);

        result.Succeeded.Should().Be(scenario == "valid-password");
        result.IsNotAllowed.Should().Be(scenario == "not-allowed");
        result.IsLockedOut.Should().Be(scenario == "already-locked-out");
        hasher.HashCalls.Should().Be(expectedDummyHashes);
        hasher.VerifyCalls.Should().Be(expectedVerifications);
    }

    [Theory]
    [DataInlineUnit("nested-attempt", 1, 0)]
    [DataInlineUnit("read", 1, 0)]
    [DataInlineUnit("lockout-write", 0, 1)]
    [DataInlineUnit("commit", 0, 1)]
    public async Task Password_Store_Failure_Should_Perform_Exactly_One_Hash(
        string failure, int expectedDummyHashes, int expectedVerifications)
    {
        var hasher = new CountingPasswordHasher<IdentityUser>();
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, enablePasswordTwoFactor: true, passwordHasher: hasher);
        var store = (IUserPasswordStore<IdentityUser>)fixture.RecoveryStore;
        var error = new InvalidOperationException("Password store unavailable.");
        if (failure == "nested-attempt")
            ((IIdentityAttemptStore<IdentityUser>)store).IsAttemptActive.Returns(true);
        if (failure == "read")
            store.GetPasswordHashAsync(fixture.User, Arg.Any<CancellationToken>()).Returns(Task.FromException<string?>(error));
        if (failure == "lockout-write")
            store.UpdateAsync(fixture.User, Arg.Any<CancellationToken>()).Returns(Task.FromException<IdentityResult>(error));
        fixture.FailCommit = failure == "commit";

        var result = await fixture.Manager.CheckPasswordSignInAsync(fixture.User, "incorrect", lockoutOnFailure: true);

        result.Should().BeSameAs(UnavailableSignInResult.Instance);
        fixture.Committed.Should().BeFalse();
        hasher.HashCalls.Should().Be(expectedDummyHashes);
        hasher.VerifyCalls.Should().Be(expectedVerifications);
        fixture.Manager.UserManager.PasswordHasher.Should().BeSameAs(hasher);
    }

    [Fact]
    public async Task TwoFactorCookieServices_Should_Delegate_Keyed_And_Required_Service_Resolution()
    {
        var auth = Substitute.For<IAuthenticationService>();
        var keyedAuth = Substitute.For<IAuthenticationService>();
        await using var provider = new ServiceCollection()
            .AddSingleton(auth)
            .AddKeyedSingleton("alt-auth", keyedAuth)
            .AddKeyedSingleton("greeting", "hello-keyed")
            .BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };

        await TwoFactorCookieServices.RunAsync(http, () =>
        {
            var scoped = http.RequestServices;
            scoped.Should().BeAssignableTo<IKeyedServiceProvider>();
            scoped.Should().BeAssignableTo<ISupportRequiredService>();
            scoped.GetKeyedService<string>("greeting").Should().Be("hello-keyed");
            scoped.GetRequiredKeyedService<string>("greeting").Should().Be("hello-keyed");
            scoped.GetRequiredService<IAuthenticationService>().Should().BeSameAs(scoped);
            scoped.GetKeyedService<IAuthenticationService>(null).Should().BeSameAs(scoped);
            scoped.GetRequiredKeyedService<IAuthenticationService>(null).Should().BeSameAs(scoped);
            scoped.GetKeyedService<IAuthenticationService>("alt-auth").Should().BeSameAs(keyedAuth);
            ((ISupportRequiredService)scoped).GetRequiredService(typeof(IServiceProviderIsService)).Should().NotBeNull();
            return Task.FromResult(SignInResult.Success);
        });

        http.RequestServices.Should().BeSameAs(provider);

        var plainProvider = Substitute.For<IServiceProvider>();
        plainProvider.GetService(typeof(IAuthenticationService)).Returns(auth);
        var plainHttp = new DefaultHttpContext { RequestServices = plainProvider };
        await TwoFactorCookieServices.RunAsync(plainHttp, () =>
        {
            Action getKeyed = () => _ = plainHttp.RequestServices.GetKeyedService<string>("greeting");
            Action getRequiredKeyed = () => _ = plainHttp.RequestServices.GetRequiredKeyedService<string>("greeting");
            getKeyed.Should().Throw<InvalidOperationException>();
            getRequiredKeyed.Should().Throw<InvalidOperationException>();
            plainHttp.RequestServices.GetRequiredService<IAuthenticationService>().Should().BeSameAs(plainHttp.RequestServices);
            return Task.FromResult(SignInResult.Success);
        });
    }
}
