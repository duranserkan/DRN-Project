using System.Diagnostics;
using System.Text.Json;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Identity;
using Sample.Hosted.Settings;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Auth;

public class DrnSignInManagerTests
{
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
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public void Failed_Event_Capture_Should_Attempt_A_Marker_And_Preserve_The_Original_Log(bool markerFails)
    {
        var sink = Substitute.For<IScopedLog>();
        sink.When(x => x.AddToList(Arg.Any<string>(), Arg.Any<object>())).Do(_ => throw new InvalidOperationException());
        if (markerFails)
            sink.When(x => x.Add("IdentityEventCaptureUnavailable", true)).Do(_ => throw new InvalidOperationException());
        var http = new DefaultHttpContext();
        http.Features.Set(sink);
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(http);
        var inner = Substitute.For<ILogger>();
        inner.IsEnabled(LogLevel.Warning).Returns(true);
        var services = new ServiceCollection();
        services.AddSingleton(accessor);
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Warning).AddProvider(new SingleLoggerProvider(inner)));
        services.AddIdentityEventCapture();
        using var provider = services.BuildServiceProvider();
        var logger = provider.GetRequiredService<ILogger<UserManager<IdentityUser>>>();

        logger.LogWarning("Identity event");

        sink.Received(1).Add("IdentityEventCaptureUnavailable", true);
        inner.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(ILogger.Log)).Should().Be(1);
    }

    [Fact]
    public void Sample_SignIn_Events_Should_Use_The_Sample_Logger_Category()
    {
        var logger = Substitute.For<ILogger<SampleSignInManager>>();
        var services = new ServiceCollection().AddLogging().AddSingleton(logger);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddSingleton<IUserStore<SampleUser>>(Substitute.For<IUserEmailStore<SampleUser>>());
        services.AddSingleton(Substitute.For<IUserAdminRepository>());
        services.AddSingleton(new IdentityConfig());
        services.AddDrnIdentityApiEndpoints<SampleUser, SampleSignInManager>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<SignInManager<SampleUser>>();
        var eventId = new EventId(17, "SignInProbe");
        Func<string, Exception?, string> formatter = (state, _) => state;

        manager.Logger.Log(LogLevel.Information, eventId, "sign-in", null, formatter);

        logger.Received(1).Log(LogLevel.Information, eventId, "sign-in", null, formatter);
    }

    [Fact]
    public void Drn_Identity_Registration_Should_Keep_Host_Manager_Factories_And_Register_Event_Capture_Idempotently()
    {
        var services = new ServiceCollection();
        services.AddIdentityCore<IdentityUser>().AddRoles<IdentityRole>();
        var users = ServiceDescriptor.Scoped<UserManager<IdentityUser>>(_ => throw new NotSupportedException());
        var roles = ServiceDescriptor.Scoped<RoleManager<IdentityRole>>(_ => throw new NotSupportedException());
        var originalUsers = services.Single(service => service.ServiceType == users.ServiceType);
        var originalRoles = services.Single(service => service.ServiceType == roles.ServiceType);
        services.Add(users);
        services.Add(roles);

        services.AddDrnIdentityApiEndpoints<IdentityUser, TestSignInManager>();
        services.AddIdentityEventCapture();
        services.AddIdentityEventCapture();

        services.Where(service => service.ServiceType == users.ServiceType).Should().Equal(originalUsers, users);
        services.Where(service => service.ServiceType == roles.ServiceType).Should().Equal(originalRoles, roles);
        services.Last(service => service.ServiceType == typeof(SignInManager<IdentityUser>)).ImplementationType.Should().Be<TestSignInManager>();
        services.Where(service => service.ServiceType == typeof(ILoggerProvider) &&
                                  service.ImplementationType == typeof(IdentityScopedLoggerProvider))
            .Should().ContainSingle();
    }

    [Theory]
    [DataInlineUnit("Microsoft.AspNetCore.Identity.UserManager<SampleUser>", "IdentityUserEvents")]
    [DataInlineUnit("Microsoft.AspNetCore.Identity.RoleManager`1", "IdentityRoleEvents")]
    [DataInlineUnit("DRN.Framework.Hosting.Identity.DrnSignInManager<IdentityUser>", "IdentitySignInEvents")]
    [DataInlineUnit("Sample.Hosted.Identity.SampleSignInManager", "IdentitySignInEvents")]
    [DataInlineUnit("Sample.Hosted.Controllers.HomeController", null)]
    [DataInlineUnit("", null)]
    public void IdentityScopedLoggerProvider_Should_Route_Only_Identity_Manager_Categories(string category, string? expectedList)
    {
        IdentityScopedLoggerProvider.ResolveEventList(category).Should().Be(expectedList);
    }

    [Theory]
    [DataInlineUnit(true, true, "before")]
    [DataInlineUnit(true, true, "chained")]
    [DataInlineUnit(true, true, "late-module")]
    [DataInlineUnit(false, true, "chained")]
    [DataInlineUnit(true, false, "chained")]
    public void RoleManager_Should_Forward_Original_Event_And_Capture_Enabled_Request_Metadata(bool enabled, bool hasRequest, string registration)
    {
        var inner = Substitute.For<ILogger>();
        inner.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        var accessor = Substitute.For<IHttpContextAccessor>();
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var http = new DefaultHttpContext();
        http.Features.Set<IScopedLog>(log);
        accessor.HttpContext.Returns(hasRequest ? http : null);

        var services = new ServiceCollection();
        services.AddSingleton(accessor);
        services.AddLogging(logging => logging.SetMinimumLevel(enabled ? LogLevel.Warning : LogLevel.Error)
            .AddProvider(new SingleLoggerProvider(inner)));
        services.AddSingleton(Substitute.For<IRoleStore<ProjectRole>>());
        var core = services.AddIdentityCore<IdentityUser>();
        if (registration == "before") core.AddRoles<ProjectRole>();
        var api = services.AddDrnIdentityApiEndpoints<IdentityUser>();
        if (registration == "chained") api.AddRoles<ProjectRole>();
        if (registration == "late-module") core.AddRoles<ProjectRole>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<RoleManager<ProjectRole>>();
        var eventId = new EventId(23, "RoleProbe");
        var exception = new InvalidOperationException("exception-probe");
        Func<string, Exception?, string> formatter = (state, error) => $"{state} {error?.Message}";

        accessor.ClearReceivedCalls();
        manager.Logger.Log(LogLevel.Warning, eventId, "state-probe", exception, formatter);

        inner.Received(enabled ? 1 : 0).Log(LogLevel.Warning, eventId, "state-probe", exception, formatter);
        if (!enabled) _ = accessor.DidNotReceive().HttpContext;
        var logs = log.GetLogs();
        logs.Should().NotContainKey("IdentityUserEvents");
        logs.Should().NotContainKey("IdentitySignInEvents");
        if (enabled && hasRequest)
        {
            var entry = JsonSerializer.SerializeToElement(logs["IdentityRoleEvents"]).EnumerateArray().Single();
            entry.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo("EventId", "EventName", "Level");
            entry.GetProperty("EventId").GetInt32().Should().Be(eventId.Id);
            entry.GetProperty("EventName").GetString().Should().Be(eventId.Name);
            entry.GetProperty("Level").GetString().Should().Be("Warning");
        }
        else logs.Should().NotContainKey("IdentityRoleEvents");
    }

    [Theory]
    [DataInlineUnit(true, true)]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, false)]
    public async Task UserManager_Should_Forward_Password_Check_Event_And_Capture_Enabled_Metadata(bool enabled, bool hasRequest)
    {
        var inner = Substitute.For<ILogger>();
        inner.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        var accessor = Substitute.For<IHttpContextAccessor>();
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        if (hasRequest)
        {
            var http = new DefaultHttpContext();
            http.Features.Set<IScopedLog>(log);
            accessor.HttpContext.Returns(http);
        }
        else accessor.HttpContext.Returns((HttpContext?)null);

        var services = new ServiceCollection();
        services.AddSingleton(accessor);
        services.AddLogging(logging => logging.SetMinimumLevel(enabled ? LogLevel.Debug : LogLevel.Information)
            .AddProvider(new SingleLoggerProvider(inner,
                category => IdentityScopedLoggerProvider.ResolveEventList(category) == "IdentityUserEvents")));
        var store = Substitute.For<IUserPasswordStore<IdentityUser>>();
        store.GetPasswordHashAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(null));
        services.AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddDrnIdentityApiEndpoints<IdentityUser>();
        services.Should().NotContain(service => service.ServiceType == typeof(RoleManager<IdentityRole>));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();

        (await manager.CheckPasswordAsync(new IdentityUser(), "fixture-probe")).Should().BeFalse();

        var loggedCalls = inner.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(ILogger.Log)).ToArray();
        log.GetLogs().Should().NotContainKey("IdentitySignInEvents");
        if (!enabled)
        {
            loggedCalls.Should().BeEmpty();
            log.GetLogs().Should().NotContainKey("IdentityUserEvents");
            return;
        }

        var arguments = loggedCalls.Single().GetArguments();
        var eventId = (EventId)arguments[1]!;
        arguments[0].Should().Be(LogLevel.Debug);
        if (hasRequest)
        {
            var entry = JsonSerializer.SerializeToElement(log.GetLogs()["IdentityUserEvents"]).EnumerateArray().Single();
            entry.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo("EventId", "EventName", "Level");
            entry.GetProperty("EventId").GetInt32().Should().Be(eventId.Id);
            entry.GetProperty("EventName").GetString().Should().Be(eventId.Name);
            entry.GetProperty("Level").GetString().Should().Be("Debug");
        }
        else log.GetLogs().Should().NotContainKey("IdentityUserEvents");
    }

    [Theory]
    [DataInlineUnit(true, true)]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, false)]
    public void SignIn_Logger_Should_Forward_Original_Event_And_Capture_Enabled_Request_Metadata(bool enabled, bool hasRequestLog)
    {
        var inner = Substitute.For<ILogger>();
        inner.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        var accessor = Substitute.For<IHttpContextAccessor>();
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var http = new DefaultHttpContext();
        if (hasRequestLog) http.Features.Set<IScopedLog>(log);
        accessor.HttpContext.Returns(http);
        var services = new ServiceCollection();
        services.AddSingleton(accessor);
        services.AddLogging(logging => logging.SetMinimumLevel(enabled ? LogLevel.Debug : LogLevel.Information)
            .AddProvider(new SingleLoggerProvider(inner,
                category => IdentityScopedLoggerProvider.ResolveEventList(category) == "IdentitySignInEvents")));
        services.AddIdentityEventCapture();
        using var provider = services.BuildServiceProvider();
        var adapter = provider.GetRequiredService<ILogger<DrnSignInManager<IdentityUser>>>();
        var eventId = new EventId(17, "SignInProbe");
        var exception = new InvalidOperationException("exception-probe");
        Func<string, Exception?, string> formatter = (state, error) => $"{state} {error?.Message}";

        adapter.IsEnabled(LogLevel.Debug).Should().Be(enabled);
        adapter.Log(LogLevel.Debug, eventId, "state-probe", exception, formatter);

        inner.Received(enabled ? 1 : 0).Log(LogLevel.Debug, eventId, "state-probe", exception, formatter);
        if (enabled && hasRequestLog)
        {
            var events = JsonSerializer.SerializeToElement(log.GetLogs()["IdentitySignInEvents"]);
            var entry = events.EnumerateArray().Single();
            entry.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo("EventId", "EventName", "Level");
            entry.GetProperty("EventId").GetInt32().Should().Be(17);
            entry.GetProperty("EventName").GetString().Should().Be("SignInProbe");
            entry.GetProperty("Level").GetString().Should().Be("Debug");
        }
        else log.GetLogs().Should().NotContainKey("IdentitySignInEvents");
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Identity_Factory_Should_Issue_Configured_Claims_And_Native_Metadata(bool custom)
    {
        var config = custom
            ? new AuthenticationClaimConfig { Subject = new("uid"), Name = new("display"), Email = new("mail"), Roles = new("app-role") }
            : AuthenticationClaimConfig.Default;
        var store = Substitute.For<IUserRoleStore<IdentityUser>, IUserEmailStore<IdentityUser>>();
        store.GetUserIdAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>()).Returns("user");
        store.GetUserNameAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>()).Returns("User");
        store.GetRolesAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IList<string>>(["Admin"]));
        ((IUserEmailStore<IdentityUser>)store).GetEmailAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>())
            .Returns("user@example.test");
        var services = new ServiceCollection().AddLogging();
        if (custom) services.AddSingleton(config);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddSingleton(Substitute.For<IRoleStore<IdentityRole>>());
        services.AddIdentityCore<IdentityUser>().AddRoles<IdentityRole>();
        services.AddDrnIdentityApiEndpoints<IdentityUser>(options =>
        {
            options.ClaimsIdentity.UserIdClaimType = config.Subject.Type;
            options.ClaimsIdentity.UserNameClaimType = config.Name.Type;
            options.ClaimsIdentity.EmailClaimType = config.Email.Type;
            options.ClaimsIdentity.RoleClaimType = config.Roles.Type;
        });
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthenticationClaimConfig>().Should().BeSameAs(config);
        var manager = scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>();
        manager.Should().BeOfType<DrnSignInManager<IdentityUser>>();

        var principal = await manager.CreateUserPrincipalAsync(new IdentityUser());

        var identity = principal.Identity.Should().BeOfType<ClaimsIdentity>().Which;
        identity.NameClaimType.Should().Be(config.Name.Type);
        identity.RoleClaimType.Should().Be(config.Roles.Type);
        identity.Name.Should().Be("User");
        principal.IsInRole("Admin").Should().BeTrue();
        principal.HasClaim(config.Subject.Type, "user").Should().BeTrue();
        principal.HasClaim(config.Email.Type, "user@example.test").Should().BeTrue();
        var scoped = new ScopedUser(config);
        scoped.SetUser(principal);
        scoped.Id.Should().Be("user");
        scoped.Name.Should().Be(identity.Name);
        scoped.Email.Should().Be("user@example.test");
        scoped.IsInRole("Admin").Should().BeTrue();
        principal.Claims.Select(claim => claim.Type).Should().BeEquivalentTo(
            config.Subject.Type, config.Name.Type, config.Email.Type, config.Roles.Type);
    }

    [Theory]
    [DataInlineUnit(false, "missing")]
    [DataInlineUnit(false, "alias-only")]
    [DataInlineUnit(true, "wrong-user")]
    [DataInlineUnit(true, "missing")]
    [DataInlineUnit(true, "empty")]
    [DataInlineUnit(true, "conflicting-subject")]
    [DataInlineUnit(true, "conflicting-issuer")]
    [DataInlineUnit(true, "case-collision")]
    [DataInlineUnit(true, "anonymous")]
    public async Task Factory_Should_Require_Unambiguous_Authenticated_Account(bool custom, string scenario)
    {
        var config = custom ? new AuthenticationClaimConfig { Subject = new("uid") } : AuthenticationClaimConfig.Default;
        using var fixture = new SignInFixture(config);
        if (scenario is "missing" or "empty" or "alias-only" or "wrong-user")
        {
            fixture.FactoryIdentity.RemoveClaim(fixture.FactoryIdentity.FindFirst(config.Subject.Type)!);
            if (scenario == "empty") fixture.FactoryIdentity.AddClaim(new Claim(config.Subject.Type, ""));
            if (scenario == "alias-only") fixture.FactoryIdentity.AddClaim(new Claim("sub", fixture.User.Id));
            if (scenario == "wrong-user") fixture.FactoryIdentity.AddClaim(new Claim(config.Subject.Type, "other"));
        }
        if (scenario == "conflicting-subject") fixture.FactoryIdentity.AddClaim(new Claim(config.Subject.Type, "other"));
        if (scenario == "conflicting-issuer")
            fixture.FactoryIdentity.AddClaim(new Claim(config.Subject.Type, "user", ClaimValueTypes.String, "other-issuer"));
        if (scenario == "case-collision") fixture.FactoryIdentity.AddClaim(new Claim("UID", "other"));
        if (scenario == "anonymous") fixture.FactoryIdentity = new ClaimsIdentity(fixture.FactoryIdentity.Claims);

        var create = () => fixture.Manager.CreateUserPrincipalAsync(fixture.User);

        await create.Should().ThrowAsync<System.Security.SecurityException>();
    }

    [Fact]
    public async Task Factory_Claims_And_Metadata_Should_Be_Preserved_Without_Alias_Projection()
    {
        var config = new AuthenticationClaimConfig { Subject = new("uid"), Name = new("display", "username"), Roles = new("app-role", "group") };
        using var fixture = new SignInFixture(config);
        var source = fixture.FactoryIdentity;
        source.Label = "factory";
        source.BootstrapContext = "original-context";
        source.AddClaim(new Claim("username", "User", ClaimValueTypes.String, "issuer", "original"));
        source.FindFirst("username")!.Properties.Add("source", "factory");
        source.AddClaim(new Claim("group", "reader"));

        var principal = await fixture.Manager.CreateUserPrincipalAsync(fixture.User);

        var identity = principal.Identity.Should().BeOfType<ClaimsIdentity>().Which;
        identity.Should().NotBeSameAs(source);
        identity.NameClaimType.Should().Be(source.NameClaimType);
        identity.RoleClaimType.Should().Be(source.RoleClaimType);
        identity.Label.Should().Be(source.Label);
        identity.BootstrapContext.Should().BeSameAs(source.BootstrapContext);
        identity.Claims.Select(claim => claim.Type).Should().Equal(source.Claims.Select(claim => claim.Type));
        var alias = identity.FindFirst("username")!;
        alias.ValueType.Should().Be(ClaimValueTypes.String);
        alias.Issuer.Should().Be("issuer");
        alias.OriginalIssuer.Should().Be("original");
        alias.Properties["source"].Should().Be("factory");
        identity.HasClaim(config.Roles.Type, "reader").Should().BeFalse();
    }

    [Fact]
    public async Task CreateUserPrincipalAsync_Should_Strip_Stored_Ceremony_Claims_Including_AuthTime_And_Amr()
    {
        var config = new AuthenticationClaimConfig { Subject = new("uid"), Mfa = new("completed", "yes") };
        using var fixture = new SignInFixture(config);
        fixture.FactoryIdentity.AddClaim(new Claim(AuthClaimTypes.AuthenticationTime, "1700000000"));
        fixture.FactoryIdentity.AddClaim(new Claim(AuthClaimTypes.AuthenticationMethods, "hwk"));
        fixture.FactoryIdentity.AddClaim(new Claim(AuthClaimTypes.AuthenticationMethods, MfaClaimValues.Amr));
        fixture.FactoryIdentity.AddClaim(new Claim(ClaimTypes.AuthenticationMethod, "pwd"));
        fixture.FactoryIdentity.AddClaim(new Claim("completed", "yes"));
        fixture.FactoryIdentity.AddClaim(new Claim("department", "engineering"));

        var principal = await fixture.Manager.CreateUserPrincipalAsync(fixture.User);

        principal.FindAll(AuthClaimTypes.AuthenticationTime).Should().BeEmpty();
        principal.FindAll(AuthClaimTypes.AuthenticationMethods).Should().BeEmpty();
        principal.FindAll(ClaimTypes.AuthenticationMethod).Should().BeEmpty();
        principal.FindAll("completed").Should().BeEmpty();
        principal.HasClaim("department", "engineering").Should().BeTrue();
    }

    [Theory]
    [DataInlineUnit("amr", "mfa", true)]
    [DataInlineUnit("completed", "yes", true)]
    [DataInlineUnit("completed", "yes", false)]
    public async Task Direct_SignIn_Should_Map_Additional_Claims_Without_Invoking_Verification_Hook(
        string type, string value, bool suppliesMfaClaim)
    {
        var config = new AuthenticationClaimConfig { Subject = new("uid"), Mfa = new(type, value) };
        using var fixture = new SignInFixture(config);
        fixture.FactoryIdentity.AddClaim(new Claim(type, value));
        fixture.FactoryIdentity.AddClaim(new Claim("amr", "mfa"));

        await fixture.Manager.SignInWithClaimsAsync(fixture.User, false,
            suppliesMfaClaim ? [new Claim("amr", "mfa")] : [new Claim("amr", "pwd")]);

        MfaPrincipal.IsCompleted(fixture.Http.User, config).Should().Be(suppliesMfaClaim);
        fixture.Manager.VerifiedSignIns.Should().Be(0);
        fixture.Http.User.HasClaim(type, value).Should().Be(suppliesMfaClaim);
        fixture.FactoryIdentity.HasClaim(type, value).Should().BeTrue();
    }

    [Theory]
    [DataInlineUnit("authenticator", true)]
    [DataInlineUnit("authenticator", false)]
    [DataInlineUnit("nested-authenticator", true)]
    [DataInlineUnit("nested-authenticator", false)]
    [DataInlineUnit("provider", true)]
    [DataInlineUnit("provider", false)]
    [DataInlineUnit("recovery", true)]
    [DataInlineUnit("recovery", false)]
    public async Task TwoFactor_SignIn_Overloads_Should_Verify_Before_Building_The_Ticket_And_Support_Nested_Delegation(
        string mode, bool validFactor)
    {
        var config = new AuthenticationClaimConfig { Subject = new("uid"), Mfa = new("completed", "yes") };
        using var fixture = new SignInFixture(config);
        fixture.Manager.OnVerified = _ => fixture.FactoryIdentity.AddClaim(new Claim(config.Roles.Type, "SystemAdmin"));
        fixture.SetPendingTwoFactorUser();

        var result = mode switch
        {
            "nested-authenticator" => await fixture.Manager.CompleteTwoFactorSignInAsync(
                () => fixture.Manager.TwoFactorAuthenticatorSignInAsync(validFactor ? "123456" : "000000", isPersistent: true, rememberClient: false)),
            "provider" => await fixture.Manager.TwoFactorSignInAsync("Email", validFactor ? "123456" : "000000", isPersistent: true, rememberClient: false),
            "recovery" => await fixture.Manager.TwoFactorRecoveryCodeSignInAsync(validFactor ? "valid-recovery" : "invalid-recovery"),
            _ => await fixture.Manager.TwoFactorAuthenticatorSignInAsync(validFactor ? "123456" : "000000", isPersistent: true, rememberClient: false)
        };

        result.Succeeded.Should().Be(validFactor);
        fixture.Manager.VerifiedSignIns.Should().Be(validFactor ? 1 : 0);
        if (!validFactor)
        {
            (fixture.Http.User.Identity?.IsAuthenticated ?? false).Should().BeFalse();
            await fixture.Authentication.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
            return;
        }

        MfaPrincipal.IsCompleted(fixture.Http.User, config).Should().BeTrue();
        fixture.Http.User.HasClaim(config.Roles.Type, "SystemAdmin").Should().BeTrue();
        await fixture.Authentication.Received(1).SignInAsync(fixture.Http, IdentityConstants.ApplicationScheme,
            Arg.Is<ClaimsPrincipal>(principal => principal.HasClaim(config.Roles.Type, "SystemAdmin") && principal.HasClaim("completed", "yes")),
            Arg.Any<AuthenticationProperties>());
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Recovery_Code_SignIn_Should_Track_Lockout_And_Block_Locked_Out_Accounts(bool lockoutEnabled)
    {
        var config = AuthenticationClaimConfig.Default;
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Debug);
        using var fixture = new SignInFixture(config, logger, enableLockout: true,
            configureOptions: options => options.Lockout.MaxFailedAccessAttempts = 2);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        fixture.User.LockoutEnabled = lockoutEnabled;
        fixture.SetPendingTwoFactorUser();

        var first = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("   ");
        await fixture.RecoveryStore.DidNotReceiveWithAnyArgs().RedeemCodeAsync(default!, default!, default);
        first.Succeeded.Should().BeFalse();
        first.IsLockedOut.Should().BeFalse();
        fixture.User.AccessFailedCount.Should().Be(lockoutEnabled ? 1 : 0);

        var second = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("invalid-recovery");
        second.Succeeded.Should().BeFalse();
        second.IsLockedOut.Should().Be(lockoutEnabled);
        (fixture.User.LockoutEnd != null).Should().Be(lockoutEnabled);

        var third = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery");
        third.Succeeded.Should().Be(!lockoutEnabled);
        third.IsLockedOut.Should().Be(lockoutEnabled);
        var expectedRedemptions = lockoutEnabled ? 0 : 1;
        fixture.Manager.VerifiedSignIns.Should().Be(expectedRedemptions);
        await fixture.RecoveryStore.Received(expectedRedemptions)
            .RedeemCodeAsync(fixture.User, "valid-recovery", Arg.Any<CancellationToken>());

        var lockoutEntries = logger.ByEvent(HostingLogEvents.IdentityAccountLockedOut);
        var signInFailedEntries = logger.ByEvent(HostingLogEvents.IdentitySignInFailed);
        var recoveryEntries = logger.ByEvent(HostingLogEvents.IdentityRecovery);
        var logs = log.GetLogs();
        log.HasWarning.Should().BeFalse();
        log.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
        log.EventOutcome.Should().Be("failed");
        log.EventReason.Should().Be("invalid_credentials");
        logs["IdentityAuditUserId"].Should().Be(fixture.User.Id);
        logs["IdentitySignInFailureStage"].Should().Be("RecoveryCode");
        signInFailedEntries.Should().HaveCount(2);
        signInFailedEntries[0].Property("SignInStage").Should().Be("RecoveryCode");
        signInFailedEntries[0].Property("AccessFailedCount").Should().Be(lockoutEnabled ? 1 : 0);
        signInFailedEntries[1].Property("AccessFailedCount").Should().Be(lockoutEnabled ? 2 : 0);
        if (lockoutEnabled)
        {
            logs["IdentityAccessFailedCount"].Should().Be(1);
            lockoutEntries.Should().HaveCount(2);
            foreach (var entry in lockoutEntries)
            {
                entry.Level.Should().Be(LogLevel.Warning);
                entry.Property("UserId").Should().Be(fixture.User.Id);
                entry.Property("EventOutcome").Should().Be("locked_out");
                entry.Property("EventReason").Should().Be("account_locked_out");
                entry.Property("CorrelationId").Should().Be(log.CorrelationId);
            }
            int[] auditEventIds =
            [
                HostingLogEvents.IdentityAccountLockedOut.Id,
                HostingLogEvents.IdentitySignInFailed.Id,
                HostingLogEvents.IdentityRecovery.Id
            ];
            var lockoutDiagnostics = logger.Entries.Where(entry =>
                entry.Level == LogLevel.Debug &&
                !auditEventIds.Contains(entry.EventId.Id) &&
                entry.Message.Contains("locked out", StringComparison.OrdinalIgnoreCase));
            lockoutDiagnostics.Should().HaveCount(2);
            recoveryEntries.Should().HaveCount(2);
            foreach (var failed in recoveryEntries)
            {
                failed.Level.Should().Be(LogLevel.Warning);
                failed.Property("UserId").Should().Be(fixture.User.Id);
                failed.Property("EventOutcome").Should().Be("failed");
                failed.Property("EventReason").Should().Be("recovery_code_failed");
                failed.Property("CorrelationId").Should().Be(log.CorrelationId);
            }
            ((List<object>)logs["AdditionalEvents"]).Should().Equal(
                new ScopeEvent(HostingLogEvents.IdentityRecovery, "failed", "recovery_code_failed"),
                new ScopeEvent(HostingLogEvents.IdentitySignInFailed, "failed", "invalid_credentials"),
                new ScopeEvent(HostingLogEvents.IdentityRecovery, "failed", "recovery_code_failed"),
                new ScopeEvent(HostingLogEvents.IdentityAccountLockedOut, "locked_out", "account_locked_out"),
                new ScopeEvent(HostingLogEvents.IdentityAccountLockedOut, "locked_out", "account_locked_out"));
            JsonSerializer.SerializeToElement(logs["IdentitySignInEvents"]).EnumerateArray()
                .Count(entry => entry.GetProperty("EventName").GetString() == nameof(HostingLogEvents.IdentityAccountLockedOut)).Should().Be(2);
        }
        else
        {
            logs.Should().NotContainKey("IdentityAccessFailedCount");
            lockoutEntries.Should().BeEmpty();
            recoveryEntries.Should().HaveCount(3);
            foreach (var failed in recoveryEntries.Take(2))
            {
                failed.Level.Should().Be(LogLevel.Warning);
                failed.Property("UserId").Should().Be(fixture.User.Id);
                failed.Property("EventOutcome").Should().Be("failed");
                failed.Property("EventReason").Should().Be("recovery_code_failed");
                failed.Property("CorrelationId").Should().Be(log.CorrelationId);
            }
            var redeemed = recoveryEntries[2];
            redeemed.Level.Should().Be(LogLevel.Warning);
            redeemed.Property("UserId").Should().Be(fixture.User.Id);
            redeemed.Property("EventOutcome").Should().Be("redeemed");
            redeemed.Property("EventReason").Should().Be("recovery_code_redeemed");
            redeemed.Property("CorrelationId").Should().Be(log.CorrelationId);
            ((List<object>)logs["AdditionalEvents"]).Should().Equal(
                new ScopeEvent(HostingLogEvents.IdentityRecovery, "failed", "recovery_code_failed"),
                new ScopeEvent(HostingLogEvents.IdentitySignInFailed, "failed", "invalid_credentials"),
                new ScopeEvent(HostingLogEvents.IdentityRecovery, "failed", "recovery_code_failed"),
                new ScopeEvent(HostingLogEvents.IdentityRecovery, "redeemed", "recovery_code_redeemed"));
        }
    }

    [Fact]
    public async Task Recovery_Code_SignIn_Should_Reset_AccessFailedCount_After_Prior_Failure_On_Valid_Code()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Warning);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger, enableLockout: true,
            configureOptions: options => options.Lockout.MaxFailedAccessAttempts = 2);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        fixture.User.LockoutEnabled = true;
        fixture.SetPendingTwoFactorUser();

        var failed = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("invalid-recovery");
        failed.Succeeded.Should().BeFalse();
        fixture.User.AccessFailedCount.Should().Be(1);

        var succeeded = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery");
        succeeded.Succeeded.Should().BeTrue();
        fixture.User.AccessFailedCount.Should().Be(0);
        fixture.Manager.VerifiedSignIns.Should().Be(1);
        logger.ByEvent(HostingLogEvents.IdentityRecovery).Should().HaveCount(2);
        logger.ByEvent(HostingLogEvents.IdentityRecovery)[1].Property("EventOutcome").Should().Be("redeemed");
        logger.ByEvent(HostingLogEvents.IdentityAccountLockedOut).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Recovery_Code_SignIn_Should_Use_SameRequest_Cached_TwoFactor_User_Without_Incoming_Cookie(bool reachLockout)
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Warning);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger, enableLockout: true,
            configureOptions: options => options.Lockout.MaxFailedAccessAttempts = 2,
            enablePasswordTwoFactor: true);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        fixture.User.LockoutEnabled = true;
        fixture.Authentication.AuthenticateAsync(fixture.Http, Arg.Any<string>()).Returns(AuthenticateResult.NoResult());

        var passwordResult = await fixture.Manager.PasswordSignInAsync(fixture.User, "Password!1", isPersistent: false, lockoutOnFailure: true);
        passwordResult.RequiresTwoFactor.Should().BeTrue();

        var firstFailure = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("invalid-recovery");
        firstFailure.Succeeded.Should().BeFalse();
        firstFailure.IsLockedOut.Should().BeFalse();
        fixture.User.AccessFailedCount.Should().Be(1);

        if (reachLockout)
        {
            var secondFailure = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("invalid-recovery");
            secondFailure.IsLockedOut.Should().BeTrue();
            fixture.User.LockoutEnd.Should().NotBeNull();
            fixture.Manager.VerifiedSignIns.Should().Be(0);
            logger.ByEvent(HostingLogEvents.IdentityAccountLockedOut).Should().ContainSingle();
            logger.ByEvent(HostingLogEvents.IdentitySignInFailed).Should().HaveCount(2)
                .And.AllSatisfy(entry => entry.Property("EventReason").Should().Be("invalid_credentials"));
            return;
        }

        var succeeded = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery");
        succeeded.Succeeded.Should().BeTrue();
        fixture.User.AccessFailedCount.Should().Be(0);
        fixture.Manager.VerifiedSignIns.Should().Be(1);
        logger.ByEvent(HostingLogEvents.IdentitySignInFailed).Should().ContainSingle()
            .Which.Property("EventReason").Should().Be("invalid_credentials");
        logger.ByEvent(HostingLogEvents.IdentityRecovery).Should().HaveCount(2);
        logger.ByEvent(HostingLogEvents.IdentityRecovery)[1].Property("EventOutcome").Should().Be("redeemed");
        await fixture.Authentication.Received(1).SignInAsync(fixture.Http, IdentityConstants.ApplicationScheme,
            Arg.Is<ClaimsPrincipal>(principal => principal.FindFirstValue(ClaimTypes.NameIdentifier) == fixture.User.Id &&
                                                principal.HasClaim(AuthClaimTypes.AuthenticationMethods, MfaClaimValues.Amr)),
            Arg.Any<AuthenticationProperties?>());
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Recovery_Code_SignIn_Should_Reject_Missing_Pending_User_And_Disallowed_Account(bool hasPendingUser)
    {
        var config = AuthenticationClaimConfig.Default;
        using var fixture = new SignInFixture(config, enableLockout: true,
            configureOptions: options => options.SignIn.RequireConfirmedAccount = true);
        fixture.User.LockoutEnabled = true;
        fixture.Confirmation.IsConfirmedAsync(Arg.Any<UserManager<IdentityUser>>(), fixture.User).Returns(false);
        if (hasPendingUser)
            fixture.SetPendingTwoFactorUser();
        else
            fixture.Authentication.AuthenticateAsync(fixture.Http, IdentityConstants.TwoFactorUserIdScheme)
                .Returns(AuthenticateResult.NoResult());

        var result = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery");

        result.Succeeded.Should().BeFalse();
        result.IsNotAllowed.Should().Be(hasPendingUser);
        fixture.User.AccessFailedCount.Should().Be(0);
        fixture.Manager.VerifiedSignIns.Should().Be(0);
        await fixture.RecoveryStore.DidNotReceiveWithAnyArgs().RedeemCodeAsync(default!, default!, default);
        await fixture.Authentication.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
    }

    [Fact]
    public async Task SignOutAsync_Should_Reset_HttpContext_User_And_ScopedUser_To_Anonymous()
    {
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default);
        var authenticated = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, fixture.User.Id),
            new Claim(ClaimTypes.Name, fixture.User.UserName!)
        ], IdentityConstants.ApplicationScheme));
        fixture.Http.User = authenticated;
        fixture.ScopedUser.SetUser(authenticated);
        fixture.ScopedUser.Authenticated.Should().BeTrue();
        fixture.ScopedUser.Id.Should().Be(fixture.User.Id);

        await fixture.Manager.SignOutAsync();

        await fixture.Authentication.Received(1).SignOutAsync(fixture.Http, IdentityConstants.ApplicationScheme, Arg.Any<AuthenticationProperties?>());
        fixture.Http.User.Identity.Should().NotBeNull();
        fixture.Http.User.Identity!.IsAuthenticated.Should().BeFalse();
        fixture.ScopedUser.Authenticated.Should().BeFalse();
        fixture.ScopedUser.Id.Should().BeNull();
        fixture.ScopedUser.Principal.Should().BeSameAs(fixture.Http.User);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task LogSignInFailureAsync_Should_Log_Stage_Reason_UserId_And_Attempts_Into_Logger_And_ScopedLog(bool knownUser)
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Warning);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger, enableLockout: true);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        fixture.User.AccessFailedCount = 2;

        var reason = knownUser ? "invalid_credentials" : "unknown_account";
        await fixture.Manager.LogSignInFailureAsync(knownUser ? fixture.User : null, "Password", reason, fixture.Http);

        var entry = logger.ByEvent(HostingLogEvents.IdentitySignInFailed).Should().ContainSingle().Which;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Property("UserId").Should().Be(knownUser ? fixture.User.Id : "unknown");
        entry.Property("EventOutcome").Should().Be("failed");
        entry.Property("EventReason").Should().Be(reason);
        entry.Property("SignInStage").Should().Be("Password");
        entry.Property("AccessFailedCount").Should().Be(knownUser ? 2 : 0);
        entry.Property("CorrelationId").Should().Be(log.CorrelationId);

        var logs = log.GetLogs();
        log.HasWarning.Should().BeFalse();
        log.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
        log.EventOutcome.Should().Be("failed");
        log.EventReason.Should().Be(reason);
        logs["IdentitySignInFailureStage"].Should().Be("Password");
        JsonSerializer.SerializeToElement(logs["IdentitySignInEvents"]).EnumerateArray()
            .Count(item => item.GetProperty("EventName").GetString() == nameof(HostingLogEvents.IdentitySignInFailed)).Should().Be(1);
        if (knownUser)
        {
            logs["IdentityAuditUserId"].Should().Be(fixture.User.Id);
            logs["IdentityAccessFailedCount"].Should().Be(2);
        }
        else
        {
            logs.Should().NotContainKey("IdentityAuditUserId");
            logs.Should().NotContainKey("IdentityAccessFailedCount");
        }
    }

    [Fact]
    public async Task Failed_Recovery_Should_Count_The_Attempt_Even_When_Audit_Lookup_Fails()
    {
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, enableLockout: true);
        fixture.User.LockoutEnabled = true;
        fixture.SetPendingTwoFactorUser();
        var store = (IUserLockoutStore<IdentityUser>)fixture.RecoveryStore;
        store.GetAccessFailedCountAsync(fixture.User, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<int>(new InvalidOperationException()));

        var result = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("invalid-recovery");

        result.Succeeded.Should().BeFalse();
        fixture.User.AccessFailedCount.Should().Be(1);
    }

    [Fact]
    public async Task Audit_Lookup_Failures_Should_Remain_Distinct_From_Zero_Attempts_And_Unknown_Users()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>();
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger, enableLockout: true);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        var store = fixture.Http.RequestServices.GetRequiredService<IUserStore<IdentityUser>>();
        store.GetUserIdAsync(fixture.User, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<string>(new InvalidOperationException("private subject")));
        ((IUserLockoutStore<IdentityUser>)store).GetAccessFailedCountAsync(fixture.User, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<int>(new InvalidOperationException("private count")));

        await fixture.Manager.LogSignInFailureAsync(fixture.User, "Password", "invalid_credentials", fixture.Http);

        var entry = logger.ByEvent(HostingLogEvents.IdentitySignInFailed).Should().ContainSingle().Which;
        entry.Property("UserId").Should().Be("unavailable");
        entry.Property("AccessFailedCount").Should().BeNull();
        entry.Message.Should().NotContain("private");
        log.HasWarning.Should().BeTrue();
        var fields = log.GetLogs();
        fields["IdentityAuditCaptureUnavailable"].Should().Be(true);
        fields.Should().NotContainKey("IdentityAuditUserId").And.NotContainKey("IdentityAccessFailedCount");
        JsonSerializer.Serialize(fields).Should().NotContain("private subject").And.NotContain("private count");
    }

    [Fact]
    public async Task IdentityManagerLogging_Should_Isolate_Failing_Diagnostic_Sinks()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>();
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger, enableLockout: true);
        var failingLog = Substitute.For<IScopedLog>();
        failingLog.TraceId.Returns(_ => throw new InvalidOperationException("sink failure"));
        failingLog.When(log => log.WithEvent(Arg.Any<ScopeEvent>())).Do(_ => throw new InvalidOperationException("sink failure"));
        fixture.Http.Features.Set(failingLog);

        var act = async () =>
        {
            await fixture.Manager.LogIdentityEventAsync(fixture.User, HostingLogEvents.IdentityFactorChanged,
                "disabled", "authenticator_disabled", LogLevel.Warning, fixture.Http);
            await fixture.Manager.LogIdentityEventAsync(fixture.User, HostingLogEvents.IdentityRevocation,
                "completed", "password_changed", LogLevel.Information, fixture.Http);
        };

        await act.Should().NotThrowAsync();
        logger.ByEvent(HostingLogEvents.IdentityFactorChanged).Should().ContainSingle();
        logger.ByEvent(HostingLogEvents.IdentityRevocation).Should().ContainSingle();
    }

    [Fact]
    public async Task IdentityAuditLogging_Should_Use_W3C_TraceId_Only_And_Never_Emit_Zero_TraceId()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>();
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger);
        var previous = Activity.Current;
        Activity.Current = null;
        try
        {
            using (var hierarchical = new Activity("non-w3c-audit"))
            {
                hierarchical.SetIdFormat(ActivityIdFormat.Hierarchical);
                hierarchical.Start();
                await fixture.Manager.LogIdentityEventAsync(fixture.User, HostingLogEvents.IdentityRecovery,
                    "failed", "recovery_code_failed", LogLevel.Warning, fixture.Http);
            }

            logger.Entries[0].Property("TraceId").Should().BeNull();

            string expectedW3CTraceId;
            using (var w3c = new Activity("w3c-audit"))
            {
                w3c.SetIdFormat(ActivityIdFormat.W3C);
                w3c.Start();
                expectedW3CTraceId = w3c.TraceId.ToString();
                await fixture.Manager.LogIdentityEventAsync(fixture.User, HostingLogEvents.IdentityRecovery,
                    "redeemed", "recovery_code_redeemed", LogLevel.Warning, fixture.Http);
            }

            logger.Entries[1].Property("TraceId").Should().Be(expectedW3CTraceId);

            using var settings = SettingsProvider.Development();
            var scopedLogWithoutTrace = new ScopedLog(settings);
            scopedLogWithoutTrace.TraceId.Should().BeNull();
            fixture.Http.Features.Set<IScopedLog>(scopedLogWithoutTrace);
            using (var laterW3C = new Activity("later-w3c-audit"))
            {
                laterW3C.SetIdFormat(ActivityIdFormat.W3C);
                laterW3C.Start();
                await fixture.Manager.LogIdentityEventAsync(fixture.User, HostingLogEvents.IdentityRevocation,
                    "completed", "sign_out", LogLevel.Information, fixture.Http);
            }

            logger.Entries[2].Property("TraceId").Should().BeNull();
            logger.Entries[2].Property("CorrelationId").Should().Be(scopedLogWithoutTrace.CorrelationId);
        }
        finally
        {
            Activity.Current = previous;
        }
    }

    [Fact]
    public async Task IdentityAuditLogging_Should_Record_First_NonEmpty_IdentityAuditUserId_Without_Overwriting()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>();
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger);
        using var settings = SettingsProvider.Development();

        var anonymousOnlyLog = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(anonymousOnlyLog);
        await fixture.Manager.LogSignInFailureAsync(user: null, "TwoFactor", "missing_two_factor_session", fixture.Http);
        anonymousOnlyLog.GetLogs().Should().NotContainKey("IdentityAuditUserId");

        var anonymousPrimaryLog = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(anonymousPrimaryLog);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "user-2")], IdentityConstants.ApplicationScheme));

        await fixture.Manager.LogSignInFailureAsync(user: null, "TwoFactor", "missing_two_factor_session", fixture.Http);
        fixture.Manager.LogIdentityEvent(principal, HostingLogEvents.IdentityRevocation,
            "forced", "expired_two_factor_sign_out", LogLevel.Warning, fixture.Http);
        await fixture.Manager.LogIdentityEventAsync(new IdentityUser { Id = "other-user" }, HostingLogEvents.IdentityRecovery,
            "completed", "later_event", LogLevel.Information, fixture.Http);

        anonymousPrimaryLog.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
        var anonymousLogs = anonymousPrimaryLog.GetLogs();
        anonymousLogs["IdentityAuditUserId"].Should().Be("user-2");
        ((List<object>)anonymousLogs["AdditionalEvents"]).Should().Equal(
            new ScopeEvent(HostingLogEvents.IdentityRevocation, "forced", "expired_two_factor_sign_out"),
            new ScopeEvent(HostingLogEvents.IdentityRecovery, "completed", "later_event"));
        logger.ByEvent(HostingLogEvents.IdentityRevocation).Should().ContainSingle()
            .Which.Property("UserId").Should().Be("user-2");

        var identifiedPrimaryLog = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(identifiedPrimaryLog);
        await fixture.Manager.LogIdentityEventAsync(fixture.User, HostingLogEvents.IdentityFactorChanged,
            "enabled", "authenticator_enabled", LogLevel.Information, fixture.Http);
        await fixture.Manager.LogIdentityEventAsync(new IdentityUser { Id = "other-user" }, HostingLogEvents.IdentityRevocation,
            "completed", "password_changed", LogLevel.Information, fixture.Http);

        var identifiedLogs = identifiedPrimaryLog.GetLogs();
        identifiedLogs["IdentityAuditUserId"].Should().Be(fixture.User.Id);
        ((List<object>)identifiedLogs["AdditionalEvents"]).Should().Equal(
            new ScopeEvent(HostingLogEvents.IdentityRevocation, "completed", "password_changed"));
        logger.ByEvent(HostingLogEvents.IdentityRevocation)[^1].Property("UserId").Should().Be("other-user");

        var prePopulatedAnonymousLog = new ScopedLog(settings);
        prePopulatedAnonymousLog.WithEvent(new ScopeEvent(
            HostingLogEvents.MfaAuthorizationExemption, "exemption", "mfa_exempt_requirement"));
        fixture.Http.Features.Set<IScopedLog>(prePopulatedAnonymousLog);
        await fixture.Manager.LogSignInFailureAsync(user: null, "TwoFactor", "missing_two_factor_session", fixture.Http);
        fixture.Manager.LogIdentityEvent(principal, HostingLogEvents.IdentityRevocation,
            "forced", "expired_two_factor_sign_out", LogLevel.Warning, fixture.Http);

        prePopulatedAnonymousLog.EventId.Should().Be(HostingLogEvents.MfaAuthorizationExemption.Id);
        prePopulatedAnonymousLog.GetLogs()["IdentityAuditUserId"].Should().Be("user-2");

        var prePopulatedIdentifiedLog = new ScopedLog(settings);
        prePopulatedIdentifiedLog.WithEvent(new ScopeEvent(
            HostingLogEvents.MfaAuthorizationExemption, "exemption", "mfa_exempt_requirement"));
        fixture.Http.Features.Set<IScopedLog>(prePopulatedIdentifiedLog);
        await fixture.Manager.LogIdentityEventAsync(fixture.User, HostingLogEvents.IdentityFactorChanged,
            "enabled", "authenticator_enabled", LogLevel.Information, fixture.Http);
        await fixture.Manager.LogIdentityEventAsync(new IdentityUser { Id = "other-user" }, HostingLogEvents.IdentityRevocation,
            "completed", "password_changed", LogLevel.Information, fixture.Http);

        prePopulatedIdentifiedLog.EventId.Should().Be(HostingLogEvents.MfaAuthorizationExemption.Id);
        prePopulatedIdentifiedLog.GetLogs()["IdentityAuditUserId"].Should().Be(fixture.User.Id);
    }

    [Theory]
    [DataInlineUnit("succeeded", true, "Password", null)]
    [DataInlineUnit("locked-out", true, "Password", null)]
    [DataInlineUnit("two-factor", true, "TwoFactor", "missing_second_factor")]
    [DataInlineUnit("failed", false, "Password", "unknown_account")]
    [DataInlineUnit("failed", false, "TwoFactor", "missing_two_factor_session")]
    [DataInlineUnit("not-allowed", true, "Password", "not_allowed")]
    [DataInlineUnit("failed", true, "Authenticator", "invalid_credentials")]
    public async Task LogSignInResultFailureAsync_Should_Map_Reasons_And_Skip_Succeeded_And_LockedOut(
        string outcome, bool knownUser, string stage, string? expectedReason)
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Warning);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        var result = outcome switch
        {
            "succeeded" => SignInResult.Success,
            "locked-out" => SignInResult.LockedOut,
            "two-factor" => SignInResult.TwoFactorRequired,
            "not-allowed" => SignInResult.NotAllowed,
            _ => SignInResult.Failed
        };

        await fixture.Manager.LogSignInResultFailureAsync(knownUser ? fixture.User : null, stage, result, fixture.Http);

        if (expectedReason == null)
        {
            log.Event.Should().BeNull();
            logger.Entries.Should().BeEmpty();
            return;
        }

        log.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
        log.EventOutcome.Should().Be("failed");
        log.EventReason.Should().Be(expectedReason);
        var entry = logger.ByEvent(HostingLogEvents.IdentitySignInFailed).Should().ContainSingle().Which;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Property("SignInStage").Should().Be(stage);
        entry.Property("EventReason").Should().Be(expectedReason);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task IdentityAuditLogging_Should_Propagate_OperationCanceledException_Only_When_Request_Is_Aborted(bool requestAborted)
    {
        var store = Substitute.For<IUserStore<IdentityUser>>();
        store.GetUserIdAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<string>(new OperationCanceledException()));
        var logger = new RecordingLogger<UserManager<IdentityUser>>();
        using var users = new UserManager<IdentityUser>(store, Options.Create(new IdentityOptions()),
            new PasswordHasher<IdentityUser>(), [], [], new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(), Substitute.For<IServiceProvider>(), logger);
        using var cts = new CancellationTokenSource();
        if (requestAborted) await cts.CancelAsync();
        var http = new DefaultHttpContext { RequestAborted = cts.Token };

        var act = () => users.LogIdentityEventAsync(new IdentityUser { Id = "u1" }, HostingLogEvents.IdentityRecovery,
            "failed", "password_reset_failed", LogLevel.Warning, http);

        if (requestAborted)
        {
            await act.Should().ThrowAsync<OperationCanceledException>();
            return;
        }

        await act.Should().NotThrowAsync();
        logger.ByEvent(HostingLogEvents.IdentityRecovery).Should().ContainSingle()
            .Which.Property("UserId").Should().Be("unavailable");
    }

    [Theory]
    [DataInlineUnit("matching", true)]
    [DataInlineUnit("different-marker", true)]
    [DataInlineUnit("other-account", false)]
    [DataInlineUnit("conflicting-subject", false)]
    [DataInlineUnit("other-issuer", false)]
    public async Task Explicit_Refresh_Should_Preserve_Original_Evidence_Only_For_The_Same_Account(string scenario, bool allowed)
    {
        var config = new AuthenticationClaimConfig { Subject = new("uid"), Mfa = new("completed", "yes") };
        using var fixture = new SignInFixture(config);
        var source = new ClaimsIdentity([
            new Claim("uid", scenario == "other-account" ? "other" : "user", ClaimValueTypes.String,
                scenario == "other-issuer" ? "other-issuer" : ClaimsIdentity.DefaultIssuer),
            new Claim("amr", "pwd"), new Claim("amr", "otp"), new Claim("completed", "yes"),
            new Claim("auth_time", "1700000000", ClaimValueTypes.Integer64)
        ], IdentityConstants.ApplicationScheme);
        source.FindFirst("completed")!.Properties.Add("evidence", "original");
        if (scenario == "different-marker")
        {
            source.RemoveClaim(source.FindFirst("completed")!);
            source.AddClaim(new Claim("amr", "mfa"));
        }
        if (scenario == "conflicting-subject") source.AddClaim(new Claim(config.Subject.Type, "other"));
        var properties = new AuthenticationProperties { IsPersistent = true };
        fixture.Authentication.AuthenticateAsync(fixture.Http, IdentityConstants.ApplicationScheme)
            .Returns(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(source), properties, IdentityConstants.ApplicationScheme)));
        fixture.FactoryIdentity.AddClaim(new Claim("auth_time", "1800000000"));
        fixture.FactoryIdentity.AddClaim(new Claim("completed", "yes"));

        var refresh = () => fixture.Manager.RefreshSignInAsync(fixture.User);
        if (scenario == "other-issuer")
            await refresh.Should().ThrowAsync<System.Security.SecurityException>();
        else
            await refresh();

        fixture.Manager.VerifiedSignIns.Should().Be(0);
        if (!allowed)
        {
            await fixture.Authentication.DidNotReceive().SignInAsync(Arg.Any<HttpContext>(), Arg.Any<string>(),
                Arg.Any<ClaimsPrincipal>(), Arg.Any<AuthenticationProperties>());
            return;
        }
        await fixture.Authentication.Received(1).SignInAsync(fixture.Http, IdentityConstants.ApplicationScheme,
            Arg.Any<ClaimsPrincipal>(), properties);
        var renewed = fixture.Http.User;
        string[] expectedMethods = scenario == "different-marker" ? ["pwd", "otp", "mfa"] : ["pwd", "otp"];
        renewed.FindAll("amr").Select(claim => claim.Value).Should().Equal(expectedMethods);
        if (scenario == "different-marker")
            renewed.FindFirst("completed").Should().BeNull();
        else
            renewed.FindFirst("completed")!.Properties["evidence"].Should().Be("original");
        renewed.FindFirst("auth_time")!.Value.Should().Be("1700000000");
        MfaPrincipal.IsCompleted(renewed, config).Should().Be(scenario != "different-marker");
        source.FindFirst("auth_time")!.Value.Should().Be("1700000000");
    }

    [Theory]
    [DataInlineUnit(false, false, null)]
    [DataInlineUnit(true, false, null)]
    [DataInlineUnit(true, true, "urn:mfa")]
    public async Task SignInWithClaimsAsync_Should_Not_Issue_Unearned_MultiValue_Or_Untrusted_Mfa_Claims(
        bool hasIssuedValue, bool trustLocalIssuer, string? expectedAcr)
    {
        var mfaConfig = (hasIssuedValue, trustLocalIssuer) switch
        {
            (false, _) => new MfaClaimConfig("amr", ["hwk", "otp", "mfa"]),
            (true, true) => new MfaClaimConfig("acr", ["urn:mfa", "urn:hwk"], issuedClaimValue: "urn:mfa"),
            (true, false) => new MfaClaimConfig("acr", ["urn:mfa", "urn:hwk"], ["https://external.idp"], "urn:mfa")
        };
        var config = new AuthenticationClaimConfig { Mfa = mfaConfig };
        using var fixture = new SignInFixture(config);

        await fixture.Manager.SignInWithClaimsAsync(fixture.User, null, [new Claim(AuthClaimTypes.AuthenticationMethods, MfaClaimValues.Amr)]);

        var signedIn = fixture.Http.User;
        signedIn.FindAll(AuthClaimTypes.AuthenticationMethods).Select(c => c.Value).Should().Equal(MfaClaimValues.Amr);
        if (expectedAcr == null)
            signedIn.FindAll("acr").Should().BeEmpty();
        else
            signedIn.FindAll("acr").Select(c => c.Value).Should().Equal(expectedAcr);
    }

    [Fact]
    public async Task Same_Request_External_Recovery_Should_Use_The_Challenging_Provider_And_Ignore_An_Incoming_Cookie()
    {
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, enablePasswordTwoFactor: true);
        var store = (IUserLoginStore<IdentityUser>)fixture.Http.RequestServices.GetRequiredService<IUserStore<IdentityUser>>();
        store.FindByLoginAsync("CurrentProvider", "account", Arg.Any<CancellationToken>()).Returns(fixture.User);
        var scheme = IdentityConstants.TwoFactorUserIdScheme;
        var stale = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, fixture.User.Id),
            new Claim(ClaimTypes.AuthenticationMethod, "PreviousProvider")
        ], scheme));
        fixture.Authentication.AuthenticateAsync(fixture.Http, scheme)
            .Returns(AuthenticateResult.Success(new AuthenticationTicket(stale, scheme)));

        var challenge = await fixture.Manager.ExternalLoginSignInAsync("CurrentProvider", "account", isPersistent: false);
        challenge.RequiresTwoFactor.Should().BeTrue();
        var result = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery");

        result.Succeeded.Should().BeTrue();
        await fixture.Authentication.DidNotReceive().AuthenticateAsync(fixture.Http, scheme);
        await fixture.Authentication.Received(1).SignOutAsync(fixture.Http, IdentityConstants.ExternalScheme, Arg.Any<AuthenticationProperties?>());
        await fixture.Authentication.Received(1).SignInAsync(fixture.Http, IdentityConstants.ApplicationScheme,
            Arg.Is<ClaimsPrincipal>(principal => principal.HasClaim(ClaimTypes.AuthenticationMethod, "CurrentProvider") &&
                !principal.HasClaim(ClaimTypes.AuthenticationMethod, "PreviousProvider")), Arg.Any<AuthenticationProperties?>());
    }

    [Fact]
    public async Task SameRequest_Password_And_Recovery_Login_Should_Not_Copy_Incoming_Cookie_External_Provider()
    {
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, enablePasswordTwoFactor: true);
        var otherUserPending = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "other-user"),
            new Claim(ClaimTypes.AuthenticationMethod, "ExternalIdP")
        ], IdentityConstants.TwoFactorUserIdScheme));
        fixture.Authentication.AuthenticateAsync(fixture.Http, IdentityConstants.TwoFactorUserIdScheme)
            .Returns(AuthenticateResult.Success(new AuthenticationTicket(otherUserPending, IdentityConstants.TwoFactorUserIdScheme)));

        var passwordResult = await fixture.Manager.PasswordSignInAsync(fixture.User, "Password!1", isPersistent: false, lockoutOnFailure: true);
        passwordResult.RequiresTwoFactor.Should().BeTrue();

        var recoveryResult = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery");
        recoveryResult.Succeeded.Should().BeTrue();
        await fixture.Authentication.DidNotReceive().SignOutAsync(fixture.Http, IdentityConstants.ExternalScheme, Arg.Any<AuthenticationProperties?>());
        await fixture.Authentication.Received(1).SignInAsync(fixture.Http, IdentityConstants.ApplicationScheme,
            Arg.Is<ClaimsPrincipal>(principal =>
                principal.FindFirstValue(ClaimTypes.NameIdentifier) == fixture.User.Id &&
                principal.HasClaim(AuthClaimTypes.AuthenticationMethods, MfaClaimValues.Amr) &&
                !principal.HasClaim(ClaimTypes.AuthenticationMethod, "ExternalIdP")),
            Arg.Any<AuthenticationProperties?>());
    }

    [Fact]
    public async Task Recovery_Code_SignIn_When_Lockout_Reset_Fails_Should_Audit_Failure()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>(LogLevel.Warning);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger, enableLockout: true);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        fixture.User.AccessFailedCount = 1;
        fixture.SetPendingTwoFactorUser();

        var store = fixture.Http.RequestServices.GetRequiredService<IUserStore<IdentityUser>>();
        store.UpdateAsync(fixture.User, Arg.Any<CancellationToken>()).Returns(
            IdentityResult.Success,
            IdentityResult.Failed(new IdentityError { Code = "ConcurrencyFailure", Description = "Conflict" }));

        var result = await fixture.Manager.TwoFactorRecoveryCodeSignInAsync("valid-recovery");

        result.Succeeded.Should().BeFalse();
        var entry = logger.ByEvent(HostingLogEvents.IdentityRecovery).Should().ContainSingle().Which;
        entry.Property("EventOutcome").Should().Be("failed");
        entry.Property("EventReason").Should().Be("recovery_lockout_reset_failed");
        log.EventReason.Should().Be("recovery_lockout_reset_failed");
    }

    public sealed class ProjectRole : IdentityRole;

    private sealed record RecordedLogEntry(LogLevel Level, EventId EventId, IReadOnlyList<KeyValuePair<string, object?>> Properties, string Message)
    {
        public object? Property(string key) => Properties.Single(pair => pair.Key == key).Value;
    }

    private sealed class RecordingLogger<TCategory>(LogLevel minLevel = LogLevel.Trace) : ILogger<TCategory>
    {
        public List<RecordedLogEntry> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= minLevel;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            IReadOnlyList<KeyValuePair<string, object?>> properties = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.ToArray()
                : [];
            Entries.Add(new RecordedLogEntry(logLevel, eventId, properties, formatter(state, exception)));
        }

        public RecordedLogEntry[] ByEvent(EventId eventId) =>
            Entries.Where(entry => entry.EventId.Id == eventId.Id && entry.EventId.Name == eventId.Name).ToArray();
    }

    private sealed class TestSignInManager(UserManager<IdentityUser> users, IHttpContextAccessor accessor,
        IUserClaimsPrincipalFactory<IdentityUser> factory, IOptions<IdentityOptions> options, ILogger<DrnSignInManager<IdentityUser>> logger,
        IAuthenticationSchemeProvider schemes, IUserConfirmation<IdentityUser> confirmation, AuthenticationClaimConfig config)
        : DrnSignInManager<IdentityUser>(users, accessor, factory, options, logger, schemes, confirmation, config)
    {
        public int VerifiedSignIns { get; private set; }
        public Action<IdentityUser>? OnVerified { get; set; }

        protected override Task OnTwoFactorSignInVerifiedAsync(IdentityUser user)
        {
            VerifiedSignIns++;
            OnVerified?.Invoke(user);
            return Task.CompletedTask;
        }
    }

    private sealed class SingleLoggerProvider(ILogger logger, Func<string, bool>? categoryFilter = null) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) =>
            categoryFilter == null || categoryFilter(categoryName)
                ? logger
                : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public void Dispose() { }
    }

    private sealed class SignInFixture : IDisposable
    {
        private readonly ServiceProvider _services;
        private readonly UserManager<IdentityUser> _users;
        public IdentityUser User { get; } = new() { Id = "user", UserName = "User" };
        public ClaimsIdentity FactoryIdentity { get; set; }
        [IgnoreLog, Sensitive(false, Justification = "Mock authentication service, not credentials.")]
        public IAuthenticationService Authentication { get; } = Substitute.For<IAuthenticationService>();
        internal IUserTwoFactorRecoveryCodeStore<IdentityUser> RecoveryStore { get; }
        internal IUserConfirmation<IdentityUser> Confirmation { get; } = Substitute.For<IUserConfirmation<IdentityUser>>();
        public ScopedUser ScopedUser { get; }
        public DefaultHttpContext Http { get; }
        public TestSignInManager Manager { get; }

        public SignInFixture(AuthenticationClaimConfig config, ILogger<DrnSignInManager<IdentityUser>>? logger = null,
            bool enableLockout = false, Action<IdentityOptions>? configureOptions = null, bool enablePasswordTwoFactor = false)
        {
            Http = new DefaultHttpContext();
            ScopedUser = new ScopedUser(config);
            var accessor = Substitute.For<IHttpContextAccessor>();
            accessor.HttpContext.Returns(Http);
            var services = new ServiceCollection().AddSingleton(Authentication).AddSingleton(accessor).AddSingleton<IScopedUser>(ScopedUser);
            services.AddLogging(logging =>
            {
                logging.SetMinimumLevel(LogLevel.Trace);
                if (logger != null)
                    logging.AddProvider(new SingleLoggerProvider(logger,
                        category => IdentityScopedLoggerProvider.ResolveEventList(category) == "IdentitySignInEvents"));
            });
            services.AddIdentityEventCapture();
            var store = CreateUserStore(enableLockout, enablePasswordTwoFactor);
            store.GetUserIdAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>()).Returns(call => ((IdentityUser)call[0]).Id);
            store.FindByIdAsync(User.Id, Arg.Any<CancellationToken>()).Returns(User);
            store.GetUserNameAsync(User, Arg.Any<CancellationToken>()).Returns(User.UserName);
            store.FindByNameAsync("USER", Arg.Any<CancellationToken>()).Returns(User);
            store.UpdateAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>()).Returns(IdentityResult.Success);
            RecoveryStore = (IUserTwoFactorRecoveryCodeStore<IdentityUser>)store;
            RecoveryStore.RedeemCodeAsync(User, "valid-recovery", Arg.Any<CancellationToken>()).Returns(true);
            if (store is IUserLockoutStore<IdentityUser> lockout)
            {
                lockout.GetLockoutEnabledAsync(User, Arg.Any<CancellationToken>()).Returns(_ => User.LockoutEnabled);
                lockout.GetLockoutEndDateAsync(User, Arg.Any<CancellationToken>()).Returns(_ => User.LockoutEnd);
                lockout.GetAccessFailedCountAsync(User, Arg.Any<CancellationToken>()).Returns(_ => User.AccessFailedCount);
                lockout.IncrementAccessFailedCountAsync(User, Arg.Any<CancellationToken>()).Returns(_ => ++User.AccessFailedCount);
                lockout.When(x => x.ResetAccessFailedCountAsync(User, Arg.Any<CancellationToken>())).Do(_ => User.AccessFailedCount = 0);
                lockout.When(x => x.SetLockoutEndDateAsync(User, Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>()))
                    .Do(call => User.LockoutEnd = call.ArgAt<DateTimeOffset?>(1));
            }
            if (enablePasswordTwoFactor)
            {
                var passwordHash = new PasswordHasher<IdentityUser>().HashPassword(User, "Password!1");
                var passwordStore = (IUserPasswordStore<IdentityUser>)store;
                passwordStore.GetPasswordHashAsync(User, Arg.Any<CancellationToken>()).Returns(passwordHash);
                passwordStore.HasPasswordAsync(User, Arg.Any<CancellationToken>()).Returns(true);
                var twoFactorStore = (IUserTwoFactorStore<IdentityUser>)store;
                twoFactorStore.GetTwoFactorEnabledAsync(User, Arg.Any<CancellationToken>()).Returns(true);
            }
            services.AddSingleton(store).AddIdentityCore<IdentityUser>(options =>
            {
                options.ClaimsIdentity.UserIdClaimType = config.Subject.Type;
                configureOptions?.Invoke(options);
            });
            _services = services.BuildServiceProvider();
            Http.RequestServices = _services;
            _users = _services.GetRequiredService<UserManager<IdentityUser>>();
            var factorProvider = Substitute.For<IUserTwoFactorTokenProvider<IdentityUser>>();
            factorProvider.ValidateAsync("TwoFactor", "123456", _users, User).Returns(true);
            if (enablePasswordTwoFactor)
                factorProvider.CanGenerateTwoFactorTokenAsync(_users, User).Returns(true);
            _users.RegisterTokenProvider(_users.Options.Tokens.AuthenticatorTokenProvider, factorProvider);
            _users.RegisterTokenProvider("Email", factorProvider);
            FactoryIdentity = new ClaimsIdentity([new Claim(config.Subject.Type, User.Id), new Claim(ClaimTypes.Name, "User")],
                IdentityConstants.ApplicationScheme);
            var factory = Substitute.For<IUserClaimsPrincipalFactory<IdentityUser>>();
            factory.CreateAsync(User).Returns(_ => new ClaimsPrincipal(FactoryIdentity.Clone()));
            var schemes = Substitute.For<IAuthenticationSchemeProvider>();
            schemes.GetSchemeAsync(Arg.Any<string>()).Returns((AuthenticationScheme?)null);
            Manager = new TestSignInManager(_users, accessor, factory,
                _services.GetRequiredService<IOptions<IdentityOptions>>(),
                _services.GetRequiredService<ILogger<DrnSignInManager<IdentityUser>>>(),
                schemes, Confirmation, config);
        }

        private static IUserStore<IdentityUser> CreateUserStore(bool enableLockout, bool enablePasswordTwoFactor)
        {
            if (enablePasswordTwoFactor)
                return (IUserStore<IdentityUser>)Substitute.For(
                [
                    typeof(IUserTwoFactorRecoveryCodeStore<IdentityUser>),
                    typeof(IUserLockoutStore<IdentityUser>),
                    typeof(IUserPasswordStore<IdentityUser>),
                    typeof(IUserLoginStore<IdentityUser>),
                    typeof(IUserTwoFactorStore<IdentityUser>)
                ], []);

            return enableLockout
                ? Substitute.For<IUserTwoFactorRecoveryCodeStore<IdentityUser>, IUserLockoutStore<IdentityUser>>()
                : Substitute.For<IUserStore<IdentityUser>, IUserTwoFactorRecoveryCodeStore<IdentityUser>>();
        }

        public void SetPendingTwoFactorUser()
        {
            var scheme = IdentityConstants.TwoFactorUserIdScheme;
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, User.Id)], scheme);
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), scheme);
            Authentication.AuthenticateAsync(Http, scheme).Returns(AuthenticateResult.Success(ticket));
        }

        public void Dispose() => _services.Dispose();
    }
}
