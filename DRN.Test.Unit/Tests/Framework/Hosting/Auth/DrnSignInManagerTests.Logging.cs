using System.Diagnostics;
using System.Text.Json;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute.Extensions;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Identity;
using Sample.Hosted.Settings;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Auth;

public partial class DrnSignInManagerTests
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
}
