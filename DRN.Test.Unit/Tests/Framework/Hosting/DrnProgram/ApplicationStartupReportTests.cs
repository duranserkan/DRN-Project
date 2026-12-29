using System.Text.Json;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.SharedKernel.Enums;
using DRN.Framework.Utils.Logging.Diagnostics;
using DRN.Test.Utils.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;

namespace DRN.Test.Unit.Tests.Framework.Hosting.DrnProgram;

public class ApplicationStartupReportTests
{
    [Fact]
    public async Task Report_Should_Preserve_Selectors_And_Stay_Local_To_The_Host_Before_Server_Start()
    {
        using var settings = SettingsProvider.Development();
        await using var first = CreateHost();
        await using var second = CreateHost();
        var page = new PageActionDescriptor
        {
            AreaName = "Tools",
            RelativePath = "/Areas/Tools/Pages/Review.cshtml",
            ViewEnginePath = "/Review"
        };
        var validated = CreateRecorder(first, PageRoute("/tools", page, new SuppressMatchingMetadata()),
            PageRoute("/tools/review", page, new SuppressLinkGenerationMetadata()));
        second.MapGet("/resource", static () => "resource").WithName("resource");
        var resourceEndpoints = ((IEndpointRouteBuilder)second).DataSources.SelectMany(source => source.Endpoints).ToArray();

        ApplicationStartupReport.TryCapture<ClientAddressTestProgram>(first, settings, new ScopedLog(settings), validated);
        ApplicationStartupReport.TryCapture<ClientAddressTestProgram>(second, settings, new ScopedLog(settings),
            CreateRecorder(second, resourceEndpoints));

        var report = first.GetApplicationStartupReport();
        report.Should().NotBeNull();
        report.Should().BeSameAs(first.Services.GetRequiredService<ApplicationStartupReportProvider>().Report);
        report!.Endpoints.Routes.Select(route => route.Pattern).Should().Equal("/tools", "/tools/review");
        report.Endpoints.Routes.Should().OnlyContain(route => route.Area == "Tools" && route.Page == "/Review" && route.Order == 2);
        report.Endpoints.Routes.Select(route => route.SuppressMatching).Should().Equal(true, false);
        report.Endpoints.Routes.Select(route => route.SuppressLinkGeneration).Should().Equal(false, true);
        report.Pipeline.StartupFilters.IsReadOnly.Should().BeTrue();
        report.Pipeline.Middlewares.IsReadOnly.Should().BeTrue();
        var resource = second.GetApplicationStartupReport()!.Endpoints.Routes.Should().ContainSingle().Which;
        resource.Pattern.Should().Be("/resource");
        resource.HttpMethods.Should().Equal(HttpMethods.Get);
        resource.EndpointName.Should().Be("resource");
        resource.ControllerAction.Should().BeNull();
    }

    [Fact]
    public void Route_Methods_Should_Reuse_Common_Lists_And_Copy_Custom_Metadata()
    {
        var first = ApplicationRouteSummary.From(MethodRoute([HttpMethods.Get]));
        var second = ApplicationRouteSummary.From(MethodRoute([HttpMethods.Get]));
        first.HttpMethods.Should().BeSameAs(second.HttpMethods);
        List<string> methods = ["CUSTOM", "SECOND"];
        var custom = ApplicationRouteSummary.From(MethodRoute(methods));
        methods.Clear();
        custom.HttpMethods.Should().Equal("CUSTOM", "SECOND");
    }

    [Theory]
    [DataInlineUnit(AppEnvironment.Production)]
    [DataInlineUnit(AppEnvironment.Staging)]
    public async Task Non_Development_Should_Leave_Diagnostics_To_Explicit_Inspection(AppEnvironment environment)
    {
        using var baseline = SettingsProvider.Development();
        var settings = Substitute.For<IAppSettings>();
        settings.Configuration.Returns(baseline.Configuration);
        settings.Environment.Returns(environment);
        settings.ApplicationName.Returns(nameof(ProgramActionsTestProgram));
        settings.DevelopmentSettings.Returns(new DrnDevelopmentSettings());
        settings.Features.Returns(new DrnAppFeatures());
        var probe = new ProgramActionsProbe();
        probe.ReleaseAll();
        var log = Substitute.For<IScopedLog>();
        var resolutions = 0;
        await using var app = await ProgramActionsTestProgram.CreateApplicationAsync(null, settings, log, builder =>
        {
            probe.ConfigureBuilder(builder);
            builder.Services.AddSingleton<IStartupFilter>(_ =>
            {
                resolutions++;
                return Substitute.For<IStartupFilter>();
            });
        });

        resolutions.Should().Be(0);
        app.GetApplicationStartupReport().Should().BeNull();
        log.DidNotReceive().Add(nameof(RequestPipelineSummary), Arg.Any<object>());
        log.DidNotReceive().Add(nameof(ApplicationStartupReport), Arg.Any<object>());
        app.Use(static next => next);
        app.GetRequestPipelineSummary().MiddlewareDetails.Should().ContainSingle().Which.Stage.Should().Be("Unattributed");
        resolutions.Should().Be(1);
    }

    [Fact]
    public async Task Capture_Should_Not_Materialize_Pending_Routes_Or_Freeze_Conventions()
    {
        using var settings = SettingsProvider.Development();
        await using var app = CreateHost();
        var calls = 0;
        var pending = app.MapGet("/pending", static () => "ok");
        ((IEndpointConventionBuilder)pending).Add(_ => calls++);
        var startup = new StartupRecorder();
        startup.Attach(app);

        ApplicationStartupReport.TryCapture<ClientAddressTestProgram>(app, settings, new ScopedLog(settings), startup);

        calls.Should().Be(0);
        app.GetApplicationStartupReport()!.Endpoints.IsAvailable.Should().BeFalse();
        pending.WithName("after-capture").RequireAuthorization();
        var endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).Single();
        endpoint.Metadata.GetRequiredMetadata<IEndpointNameMetadata>().EndpointName.Should().Be("after-capture");
        calls.Should().Be(1);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Scoped_Log_Should_Keep_Only_Counts_And_One_Copy_Of_Registration_Names(bool redact)
    {
        using var settings = SettingsProvider.Development();
        await using var app = CreateHost();
        app.Use(static next => next);
        var log = new ScopedLog(settings);
        var startup = CreateRecorder(app, PageRoute("/private-selector", new PageActionDescriptor(), new SuppressMatchingMetadata()));
        ApplicationStartupReport.TryCapture<ClientAddressTestProgram>(app, settings, log, startup);
        var report = app.GetApplicationStartupReport()!;
        var library = new ApplicationDependency("PrivateLibrary", "private-version", "package");
        log.Add("Snapshot", report);
        log.Add("Provider", app.Services.GetRequiredService<ApplicationStartupReportProvider>());
        log.Add("Selectors", report.Endpoints);
        log.Add("Selector", report.Endpoints.Routes.Single());
        log.Add("Inventory", new ApplicationDependencySummary(true, [library]));
        log.Add("Group", new ApplicationDependencyGroup("npm", [library]));
        log.Add("Override", new ApplicationDependencyOverride("private-version", "private-target", false));
        log.Add("Library", library);

        var entries = log.GetLogs(redact);
        foreach (var key in new[] { "Snapshot", "Provider", "Selectors", "Selector", "Inventory", "Group", "Override", "Library" })
            entries[key].Should().Be(ScopedLogConventions.IgnoredLogValue);
        var pipeline = JsonSerializer.SerializeToElement(entries[nameof(RequestPipelineSummary)]);
        pipeline.GetProperty("Middlewares").EnumerateArray().Select(item => item.GetString()).Should().Equal(report.Pipeline.Middlewares);
        pipeline.GetProperty("MiddlewaresAvailable").GetBoolean().Should().BeTrue();
        pipeline.TryGetProperty("MiddlewareDetails", out _).Should().BeFalse();
        var counts = JsonSerializer.SerializeToElement(entries[nameof(ApplicationStartupReport)]);
        counts.GetProperty("Routes").GetInt32().Should().Be(1);
        counts.GetProperty("StartupChecks").GetInt32().Should().Be(0);
        JsonSerializer.Serialize(entries).Should().NotContain("private-selector").And.NotContain("private-version");
    }

    [Theory]
    [DataInlineUnit(false, false)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, true)]
    public async Task Log_Failures_Should_Leave_A_Bounded_Warning_Without_Retrying(bool failPipeline, bool failCounts)
    {
        using var settings = SettingsProvider.Development();
        await using var app = CreateHost();
        var log = Substitute.For<IScopedLog>();
        if (failPipeline)
            log.When(sink => sink.Add(nameof(RequestPipelineSummary), Arg.Any<object>()))
                .Do(_ => throw new InvalidOperationException("private log failure"));
        if (failCounts)
            log.When(sink => sink.Add(nameof(ApplicationStartupReport), Arg.Any<object>()))
                .Do(_ => throw new InvalidOperationException("private log failure"));

        ApplicationStartupReport.TryCapture<ClientAddressTestProgram>(app, settings, log, CreateRecorder(app));

        var report = app.GetApplicationStartupReport()!;
        report.Endpoints.IsAvailable.Should().BeTrue();
        report.DiagnosticWriteFailed.Should().Be(failPipeline || failCounts);
        app.Services.GetRequiredService<ApplicationStartupReportProvider>().Report.Should().BeSameAs(report);
        log.Received(2).Add(Arg.Any<string>(), Arg.Any<object>());
        log.Received(1).Add(nameof(RequestPipelineSummary), Arg.Any<object>());
        log.Received(1).Add(nameof(ApplicationStartupReport), Arg.Any<object>());
    }

    [Fact]
    public async Task Throwing_Sanitizer_Should_Leave_Only_A_Warning_And_Still_Attempt_Counts()
    {
        using var settings = SettingsProvider.Development();
        await using var app = CreateHost();
        var sanitizer = Substitute.For<IDiagnosticSanitizer>();
        sanitizer.Options.Returns(new DiagnosticLogOptions());
        sanitizer.SanitizeKey(Arg.Any<string>()).Returns(call => call.Arg<string>());
        var log = new ScopedLog(settings, sanitizer);
        sanitizer.When(s => s.SanitizeValue(nameof(RequestPipelineSummary), Arg.Any<object>()))
            .Do(_ => throw new InvalidOperationException("private sanitizer details"));

        ApplicationStartupReport.TryCapture<ClientAddressTestProgram>(app, settings, log, CreateRecorder(app));

        var report = app.GetApplicationStartupReport()!;
        report.DiagnosticWriteFailed.Should().BeTrue();
        JsonSerializer.Serialize(report).Should().NotContain("private sanitizer details");
        sanitizer.Received(1).SanitizeValue(nameof(RequestPipelineSummary), Arg.Any<object>());
        sanitizer.Received(1).SanitizeValue(nameof(ApplicationStartupReport), Arg.Any<object>());
    }

    [Fact]
    public async Task Custom_Report_Provider_Failure_Should_Not_Invalidate_Startup()
    {
        using var settings = SettingsProvider.Development();
        var probe = new ProgramActionsProbe();
        probe.ReleaseAll();
        var log = new ScopedLog(settings);

        await using var application = await ProgramActionsTestProgram.CreateApplicationAsync(
            ["--Environment=Development"], settings, log, builder =>
            {
                probe.ConfigureBuilder(builder);
                builder.Services.AddSingleton<ApplicationStartupReportProvider>(_ => throw new InvalidOperationException("private failure"));
            });

        application.GetApplicationStartupReport().Should().NotBeNull();
        var entries = log.GetLogs(redact: false);
        entries["StartupReportFailure.Category"].Should().Be("ProviderFailed");
        entries.Should().ContainKey(nameof(RequestPipelineSummary)).And.ContainKey(nameof(ApplicationStartupReport));
        JsonSerializer.Serialize(entries).Should().NotContain("private failure");
        probe.Events.Last().Should().Be("hook:2:end");
    }

    private static WebApplication CreateHost()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Services.AddSingleton<ApplicationStartupReportProvider>();
        return builder.Build();
    }

    private static StartupRecorder CreateRecorder(WebApplication app, params Endpoint[] endpoints)
    {
        var startup = new StartupRecorder
        {
            ValidatedEndpoints = new EndpointAccessor(Substitute.For<IEndpointHelper>(), endpoints, [], [], typeof(ClientAddressTestProgram))
        };
        startup.Attach(app);
        return startup;
    }

    private static RouteEndpoint PageRoute(string pattern, PageActionDescriptor page, object suppression) =>
        new(static _ => Task.CompletedTask, RoutePatternFactory.Parse(pattern), 2,
            new EndpointMetadataCollection(page, suppression), pattern);

    private static RouteEndpoint MethodRoute(IReadOnlyList<string> methods)
    {
        var metadata = Substitute.For<IHttpMethodMetadata>();
        metadata.HttpMethods.Returns(methods);
        return new RouteEndpoint(static _ => Task.CompletedTask, RoutePatternFactory.Parse("/methods"), 0,
            new EndpointMetadataCollection(metadata), "methods");
    }
}
