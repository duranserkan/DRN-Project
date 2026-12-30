using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.DrnProgram.Configurators;
using DRN.Framework.Hosting.Middlewares;
using DRN.Test.Utils.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;

namespace DRN.Test.Unit.Tests.Framework.Hosting.DrnProgram;

public class RequestPipelineSummaryTests
{
    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Summary_Should_Keep_Actual_Hook_And_Framework_Registrations_In_Order(bool disableRateLimit)
    {
        var settings = Substitute.For<IAppSettings>();
        settings.DevelopmentSettings.Returns(new DrnDevelopmentSettings { SkipValidation = true });
        settings.Features.Returns(new DrnAppFeatures { RateLimit = new DrnRateLimitOptions { Disabled = disableRateLimit } });
        var filter = Substitute.For<IStartupFilter>();
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton(filter);
        builder.Services.AddAuthentication();
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(_ => { });
        await using var app = builder.Build();
        var pipeline = new DrnPipelineConfigurator
        {
            PipelineStart = RegisterProbe,
            PreScopeStart = RegisterProbe,
            PostScopeStart = RegisterProbe,
            PreAuthentication = RegisterProbe,
            PostAuthentication = RegisterProbe,
            PostAuthorization = RegisterProbe,
            MapEndpoints = RegisterProbe,
            CreatePostAuthRateLimiterOptions = static (_, _) => new RateLimiterOptions()
        };

        var startup = new StartupRecorder();
        startup.Attach(app);
        app.UseMiddleware<ProbeMiddleware>();
        pipeline.Configure(app, settings, startup);
        app.UseMiddleware<ProbeMiddleware>();
        startup.CompleteStage("ConfigureApplication");
        ApplicationStartupReport.TryCapture<ClientAddressTestProgram>(app, settings, Substitute.For<IScopedLog>(), startup);
        var snapshot = app.GetApplicationStartupReport()!.Pipeline;
        app.UseMiddleware<ProbeMiddleware>();
        var summary = app.GetRequestPipelineSummary();

        summary.StartupFiltersAvailable.Should().BeTrue();
        summary.StartupFilters.Should().Contain(filter.GetType().FullName!);
        summary.MiddlewaresAvailable.Should().BeTrue();
        var details = summary.MiddlewareDetails;
        details.Select(item => item.Name).Should().Equal(summary.Middlewares);
        details.Select(item => item.Order).Should().Equal(Enumerable.Range(1, details.Count));
        details.Where(item => item.Name == typeof(ProbeMiddleware).FullName).Select(item => item.Stage).Should().Equal(
            "ConfigureApplication", "ConfigureApplicationPipelineStart", "ConfigureApplicationPreScopeStart",
            "ConfigureApplicationPostScopeStart", "ConfigureApplicationPreAuthentication",
            "ConfigureApplicationPostAuthentication", "ConfigureApplicationPostAuthorization",
            "MapApplicationEndpoints", "ConfigureApplication", "Unattributed");
        details.Single(item => item.Name == typeof(HttpScopeMiddleware).FullName).Stage.Should().Be("ScopeStart");
        details.Single(item => item.Name == nameof(HttpScopeMiddleware.CaptureRoutedQueryAsync)).Stage.Should().Be("Routing");
        details.Single(item => item.Name == typeof(ScopedUserMiddleware).FullName).Stage.Should().Be("Authentication");
        details.Any(item => item.Stage == "PreAuthRateLimiting" && item.Name == typeof(PreAuthRateLimitingMiddleware).FullName)
            .Should().Be(!disableRateLimit);
        details.Any(item => item.Stage == "PostAuthRateLimiting").Should().Be(!disableRateLimit);
        snapshot.MiddlewareDetails.Should().Equal(details.Take(details.Count - 1));
        summary.Middlewares.Clear();
        summary.StartupFilters.Clear();
        snapshot.Middlewares.Should().HaveCount(details.Count - 1);
        snapshot.StartupFilters.Should().Contain(filter.GetType().FullName!);
    }

    [Fact]
    public async Task Failing_Filter_Should_Preserve_Middleware_Without_Formatting_User_Objects()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton<IStartupFilter>(_ => throw new InvalidOperationException("private filter configuration"));
        await using var app = builder.Build();
        var callback = new Callback();
        app.Use(callback.Wrap);

        var summary = app.GetRequestPipelineSummary();

        summary.StartupFiltersAvailable.Should().BeFalse();
        summary.StartupFilters.Should().BeEmpty();
        summary.MiddlewaresAvailable.Should().BeTrue();
        summary.Middlewares.Should().Equal($"{typeof(Callback).FullName}.{nameof(Callback.Wrap)}");
        summary.MiddlewareDetails.Should().ContainSingle().Which.Stage.Should().Be("Unattributed");
        callback.Formatted.Should().BeFalse();
        callback.Invoked.Should().BeFalse();
    }

    private static void RegisterProbe(WebApplication app, IAppSettings settings) => app.UseMiddleware<ProbeMiddleware>();

    private sealed class ProbeMiddleware : IMiddleware
    {
        public Task InvokeAsync(HttpContext context, RequestDelegate next) => next(context);
    }

    private sealed class Callback
    {
        public bool Formatted { get; private set; }
        public bool Invoked { get; private set; }

        public RequestDelegate Wrap(RequestDelegate next)
        {
            Invoked = true;
            return next;
        }

        public override string ToString()
        {
            Formatted = true;
            return "private callback state";
        }
    }
}
