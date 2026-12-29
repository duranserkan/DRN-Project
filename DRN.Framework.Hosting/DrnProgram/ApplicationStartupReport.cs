using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Logging;
using Microsoft.AspNetCore.Builder;

namespace DRN.Framework.Hosting.DrnProgram;

/// <summary>Provides the current host's Development snapshot after successful application creation.</summary>
[Singleton<ApplicationStartupReportProvider>]
[IgnoreLog]
public sealed class ApplicationStartupReportProvider
{
    public ApplicationStartupReport? Report { get; internal set; }
}

/// <summary>Describes creation through the final validation hook, before the server starts.</summary>
[IgnoreLog]
public sealed record ApplicationStartupReport(
    string ApplicationName,
    string EnvironmentName,
    TimeSpan CreationDuration,
    bool TemporaryApplication,
    bool SkipValidation,
    IReadOnlyList<string> StartupChecks,
    RequestPipelineSummary Pipeline,
    ApplicationDependencySummary Dependencies,
    ApplicationEndpointSummary Endpoints)
{
    public IReadOnlyList<StartupStageTiming> Stages { get; init; } = [];
    public bool DiagnosticWriteFailed { get; private set; }

    internal static void TryLogFailedPipeline(WebApplication app, IScopedLog log, StartupRecorder startup)
    {
        // Keep pipeline evidence in offline startup exception reports without publishing a successful snapshot.
        try { TryLogPipeline(log, AppBuilderExtensions.GetPipelineSummary(app, startup)); }
        catch (Exception) { /* Preserve the original startup exception. */ }
    }

    internal static void TryCapture<TProgram>(WebApplication app, IAppSettings settings, IScopedLog log, StartupRecorder startup)
    {
        ApplicationStartupReport report;
        try
        {
            var development = settings.DevelopmentSettings;
            report = new ApplicationStartupReport(app.Environment.ApplicationName, app.Environment.EnvironmentName,
                startup.CreationDuration, development.TemporaryApplication, development.SkipValidation, startup.Checks,
                AppBuilderExtensions.GetPipelineSummary(app, startup), app.GetApplicationDependencySummary(),
                ApplicationEndpointSummary.Capture<TProgram>(startup.ValidatedEndpoints))
            {
                Stages = startup.Stages
            };

            ((IApplicationBuilder)app).Properties[typeof(ApplicationStartupReport).FullName!] = report;
        }
        catch (Exception)
        {
            TryAdd(log, "StartupReportFailure.Category", "CaptureFailed");
            return;
        }

        // A custom builder may omit or replace the provider. Keep publication and both log entries independent.
        try
        {
            if (app.Services.GetService<ApplicationStartupReportProvider>() is { } provider)
                provider.Report = report;
        }
        catch (Exception)
        {
            TryAdd(log, "StartupReportFailure.Category", "ProviderFailed", report);
        }

        TryLogPipeline(log, report.Pipeline, report);
        TryAdd(log, nameof(ApplicationStartupReport), new StartupCounts(report.CreationDuration, report.StartupChecks.Count,
            report.Dependencies.IsAvailable ? report.Dependencies.Libraries.Count : null,
            report.Endpoints.IsAvailable ? report.Endpoints.Routes.Count : null), report);
    }

    private static void TryLogPipeline(IScopedLog log, RequestPipelineSummary pipeline, ApplicationStartupReport? report = null) =>
        TryAdd(log, nameof(RequestPipelineSummary), new PipelineLog(pipeline.StartupFilters, pipeline.Middlewares,
            pipeline.StartupFiltersAvailable, pipeline.MiddlewaresAvailable), report);

    private static void TryAdd(IScopedLog log, string key, object value, ApplicationStartupReport? report = null)
    {
        try { log.Add(key, value); }
        catch (Exception)
        {
            // Never send a failure back through the same sink or retain its exception.
            if (report != null) report.DiagnosticWriteFailed = true;
        }
    }

    private sealed record PipelineLog(IList<string> StartupFilters, IList<string> Middlewares,
        bool StartupFiltersAvailable, bool MiddlewaresAvailable);

    private sealed record StartupCounts(TimeSpan CreationDuration, int StartupChecks, int? Libraries, int? Routes);
}
