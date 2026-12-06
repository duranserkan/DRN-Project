using System.Text.Json;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Hosting.Identity;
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
        var logger = new IdentityScopedLogger<IdentityUser>(inner, accessor, "IdentityUserEvents");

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
    public void Drn_Identity_Registration_Should_Keep_Host_Manager_Factories()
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
        services.AddUserManagerEventCapture<IdentityUser>();
        services.AddRoleManagerEventCapture<IdentityRole>();
        DrnIdentityRegistration.CompleteRoleEventCapture(services);

        services.Where(service => service.ServiceType == users.ServiceType).Should().Equal(originalUsers, users);
        services.Where(service => service.ServiceType == roles.ServiceType).Should().Equal(originalRoles, roles);
        services.Last(service => service.ServiceType == typeof(SignInManager<IdentityUser>)).ImplementationType.Should().Be(typeof(TestSignInManager));
    }

    [Fact]
    public void Explicit_Event_Capture_Should_Replace_Only_The_Effective_Standard_Manager()
    {
        IServiceCollection services = new ServiceCollection();
        var customUsers = ServiceDescriptor.Scoped<UserManager<IdentityUser>>(_ => throw new NotSupportedException());
        var customRoles = ServiceDescriptor.Scoped<RoleManager<IdentityRole>>(_ => throw new NotSupportedException());
        services.Add(customUsers);
        services.AddScoped<UserManager<IdentityUser>>();
        services.Add(customRoles);
        services.AddScoped<RoleManager<IdentityRole>>();

        services.AddUserManagerEventCapture<IdentityUser>().AddRoleManagerEventCapture<IdentityRole>();

        services[0].Should().BeSameAs(customUsers);
        services[1].ServiceType.Should().Be(customUsers.ServiceType);
        services[1].ImplementationFactory.Should().NotBeNull();
        services[2].Should().BeSameAs(customRoles);
        services[3].ServiceType.Should().Be(customRoles.ServiceType);
        services[3].ImplementationFactory.Should().NotBeNull();
    }

    [Fact]
    public void CaptureRegisteredRoleManagers_Should_Ensure_HttpContextAccessor_And_Null_Configure_Should_Not_Add_NoOp_Options()
    {
        var roleServices = new ServiceCollection().AddLogging();
        roleServices.AddSingleton(Substitute.For<IRoleStore<ProjectRole>>());
        roleServices.AddIdentityCore<IdentityUser>().AddRoles<ProjectRole>();
        roleServices.Should().NotContain(service => service.ServiceType == typeof(IHttpContextAccessor));

        IdentityManagerLogging.CaptureRegisteredRoleManagers(roleServices);

        roleServices.Should().Contain(service => service.ServiceType == typeof(IHttpContextAccessor));
        using var provider = roleServices.BuildServiceProvider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<RoleManager<ProjectRole>>().Should().NotBeNull();

        var baseline = new ServiceCollection();
        baseline.AddIdentityApiEndpoints<IdentityUser>();
        var drn = new ServiceCollection();
        drn.AddDrnIdentityApiEndpoints<IdentityUser>();

        drn.Count(service => service.ServiceType == typeof(IConfigureOptions<IdentityOptions>))
            .Should().Be(baseline.Count(service => service.ServiceType == typeof(IConfigureOptions<IdentityOptions>)));
    }

    [Theory]
    [DataInlineUnit(true, true, "before")]
    [DataInlineUnit(true, true, "chained")]
    [DataInlineUnit(true, true, "late-module")]
    [DataInlineUnit(true, true, "explicit")]
    [DataInlineUnit(false, true, "chained")]
    [DataInlineUnit(true, false, "chained")]
    public void RoleManager_Should_Forward_Original_Event_And_Capture_Enabled_Request_Metadata(bool enabled, bool hasRequest, string registration)
    {
        var logger = Substitute.For<ILogger<RoleManager<ProjectRole>>>();
        logger.IsEnabled(LogLevel.Warning).Returns(enabled);
        var accessor = Substitute.For<IHttpContextAccessor>();
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var http = new DefaultHttpContext();
        http.Features.Set<IScopedLog>(log);
        accessor.HttpContext.Returns(hasRequest ? http : null);

        var services = new ServiceCollection();
        services.AddSingleton(accessor).AddSingleton(logger);
        services.AddSingleton(Substitute.For<IRoleStore<ProjectRole>>());
        var core = services.AddIdentityCore<IdentityUser>();
        if (registration == "before") core.AddRoles<ProjectRole>();
        var api = services.AddDrnIdentityApiEndpoints<IdentityUser>();
        if (registration == "chained") api.AddRoles<ProjectRole>();
        if (registration == "explicit")
        {
            core.AddRoles<ProjectRole>();
            services.AddRoleManagerEventCapture<ProjectRole>();
        }
        if (registration == "late-module")
        {
            core.AddRoles<ProjectRole>();
            DrnIdentityRegistration.CompleteRoleEventCapture(services);
            DrnIdentityRegistration.CompleteRoleEventCapture(services);
        }
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<RoleManager<ProjectRole>>();
        var eventId = new EventId(23, "RoleProbe");
        var exception = new InvalidOperationException("exception-probe");
        Func<string, Exception?, string> formatter = (state, error) => $"{state} {error?.Message}";

        accessor.ClearReceivedCalls();
        manager.Logger.Log(LogLevel.Warning, eventId, "state-probe", exception, formatter);

        logger.Received(1).Log(LogLevel.Warning, eventId, "state-probe", exception, formatter);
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
        var logger = Substitute.For<ILogger<UserManager<IdentityUser>>>();
        logger.IsEnabled(LogLevel.Debug).Returns(enabled);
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
        services.AddSingleton(accessor).AddSingleton(logger);
        var store = Substitute.For<IUserPasswordStore<IdentityUser>>();
        store.GetPasswordHashAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(null));
        services.AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddDrnIdentityApiEndpoints<IdentityUser>();
        DrnIdentityRegistration.CompleteRoleEventCapture(services);
        services.Should().NotContain(service => service.ServiceType == typeof(RoleManager<IdentityRole>));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();

        (await manager.CheckPasswordAsync(new IdentityUser(), "fixture-probe")).Should().BeFalse();

        var forwarded = logger.ReceivedCalls().Single(call => call.GetMethodInfo().Name == nameof(ILogger.Log));
        var arguments = forwarded.GetArguments();
        var eventId = (EventId)arguments[1]!;
        arguments[0].Should().Be(LogLevel.Debug);
        log.GetLogs().Should().NotContainKey("IdentitySignInEvents");
        if (enabled && hasRequest)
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
        var logger = Substitute.For<ILogger<DrnSignInManager<IdentityUser>>>();
        logger.IsEnabled(LogLevel.Debug).Returns(enabled);
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        if (hasRequestLog) fixture.Http.Features.Set<IScopedLog>(log);
        var adapter = fixture.Manager.Logger;
        var eventId = new EventId(17, "SignInProbe");
        var exception = new InvalidOperationException("exception-probe");
        Func<string, Exception?, string> formatter = (state, error) => $"{state} {error?.Message}";

        adapter.IsEnabled(LogLevel.Debug).Should().Be(enabled);
        var scope = Substitute.For<IDisposable>();
        logger.BeginScope("scope-probe").Returns(scope);
        using var forwardedScope = adapter.BeginScope("scope-probe");
        forwardedScope.Should().BeSameAs(scope);
        adapter.Log(LogLevel.Debug, eventId, "state-probe", exception, formatter);

        logger.Received(1).Log(LogLevel.Debug, eventId, "state-probe", exception, formatter);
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
        if (scenario is "missing" or "empty")
        {
            fixture.FactoryIdentity.RemoveClaim(fixture.FactoryIdentity.FindFirst(config.Subject.Type)!);
            if (scenario == "empty") fixture.FactoryIdentity.AddClaim(new Claim(config.Subject.Type, ""));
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
        var pending = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, fixture.User.Id)], IdentityConstants.TwoFactorUserIdScheme));
        fixture.Authentication.AuthenticateAsync(fixture.Http, IdentityConstants.TwoFactorUserIdScheme)
            .Returns(AuthenticateResult.Success(new AuthenticationTicket(pending, IdentityConstants.TwoFactorUserIdScheme)));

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

    public sealed class ProjectRole : IdentityRole;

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

    private sealed class SignInFixture : IDisposable
    {
        private readonly ServiceProvider _services;
        private readonly UserManager<IdentityUser> _users;
        public IdentityUser User { get; } = new() { Id = "user", UserName = "User" };
        public ClaimsIdentity FactoryIdentity { get; set; }
        [IgnoreLog, Sensitive(false, Justification = "Mock authentication service, not credentials.")]
        public IAuthenticationService Authentication { get; } = Substitute.For<IAuthenticationService>();
        public DefaultHttpContext Http { get; }
        public TestSignInManager Manager { get; }

        public SignInFixture(AuthenticationClaimConfig config, ILogger<DrnSignInManager<IdentityUser>>? logger = null)
        {
            var services = new ServiceCollection().AddLogging().AddSingleton(Authentication);
            var store = Substitute.For<IUserStore<IdentityUser>, IUserTwoFactorRecoveryCodeStore<IdentityUser>>();
            store.GetUserIdAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>()).Returns(call => ((IdentityUser)call[0]).Id);
            store.FindByIdAsync(User.Id, Arg.Any<CancellationToken>()).Returns(User);
            store.GetUserNameAsync(User, Arg.Any<CancellationToken>()).Returns(User.UserName);
            store.FindByNameAsync("USER", Arg.Any<CancellationToken>()).Returns(User);
            store.UpdateAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>()).Returns(IdentityResult.Success);
            ((IUserTwoFactorRecoveryCodeStore<IdentityUser>)store).RedeemCodeAsync(User, "valid-recovery", Arg.Any<CancellationToken>()).Returns(true);
            services.AddSingleton(store).AddIdentityCore<IdentityUser>(options => options.ClaimsIdentity.UserIdClaimType = config.Subject.Type);
            _services = services.BuildServiceProvider();
            _users = _services.GetRequiredService<UserManager<IdentityUser>>();
            var factorProvider = Substitute.For<IUserTwoFactorTokenProvider<IdentityUser>>();
            factorProvider.ValidateAsync("TwoFactor", "123456", _users, User).Returns(true);
            _users.RegisterTokenProvider(_users.Options.Tokens.AuthenticatorTokenProvider, factorProvider);
            _users.RegisterTokenProvider("Email", factorProvider);
            Http = new DefaultHttpContext { RequestServices = _services };
            FactoryIdentity = new ClaimsIdentity([new Claim(config.Subject.Type, "user"), new Claim(ClaimTypes.Name, "User")],
                IdentityConstants.ApplicationScheme);
            var factory = Substitute.For<IUserClaimsPrincipalFactory<IdentityUser>>();
            factory.CreateAsync(Arg.Any<IdentityUser>()).Returns(_ => new ClaimsPrincipal(FactoryIdentity.Clone()));
            var accessor = Substitute.For<IHttpContextAccessor>();
            accessor.HttpContext.Returns(Http);
            var schemes = Substitute.For<IAuthenticationSchemeProvider>();
            schemes.GetSchemeAsync(Arg.Any<string>()).Returns((AuthenticationScheme?)null);
            Manager = new TestSignInManager(_users, accessor, factory,
                _services.GetRequiredService<IOptions<IdentityOptions>>(), logger ?? _services.GetRequiredService<ILogger<DrnSignInManager<IdentityUser>>>(),
                schemes, Substitute.For<IUserConfirmation<IdentityUser>>(), config);
        }

        public void Dispose() => _services.Dispose();
    }
}
