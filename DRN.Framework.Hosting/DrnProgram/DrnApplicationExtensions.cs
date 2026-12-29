using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace DRN.Framework.Hosting.DrnProgram;

public static class AppBuilderExtensions
{
    /// <summary>Reads the host's library, declared framework and frontend package inventories.</summary>
    public static ApplicationDependencySummary GetApplicationDependencySummary(this WebApplication app) =>
        ApplicationDependencySummary.Read(app.Environment.ApplicationName, AppContext.BaseDirectory, app.Environment.ContentRootPath);

    /// <summary>Returns the successful DRN Development snapshot, or null before validation and in other environments.</summary>
    public static ApplicationStartupReport? GetApplicationStartupReport(this WebApplication app) =>
        ((IApplicationBuilder)app).Properties.TryGetValue(typeof(ApplicationStartupReport).FullName!, out var value)
            ? value as ApplicationStartupReport
            : null;

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_ApplicationBuilder")]
    private static extern ApplicationBuilder GetApplicationBuilder(WebApplication app);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_components")]
    private static extern ref List<Func<RequestDelegate, RequestDelegate>> GetComponents(ApplicationBuilder builder);

    internal static List<Func<RequestDelegate, RequestDelegate>>? GetMiddlewareComponents(WebApplication app)
    {
        try
        {
            return GetComponents(GetApplicationBuilder(app));
        }
        catch (Exception)
        {
            // Private ASP.NET Core members can change independently of the host.
            return null;
        }
    }

    /// <summary>Returns startup filters and top-level middleware in registration order for this application.</summary>
    public static RequestPipelineSummary GetRequestPipelineSummary(this WebApplication app) => GetPipelineSummary(app, null);

    internal static RequestPipelineSummary GetPipelineSummary(WebApplication app, StartupRecorder? startup)
    {
        var filters = GetStartupFilters(app);
        var details = startup == null ? InspectMiddleware(app) : startup.FinishMiddleware();
        var middleware = new List<string>(details?.Count ?? 0);
        if (details != null)
            for (var i = 0; i < details.Count; i++)
                middleware.Add(details[i].Name);

        // Preserve mutable lists for on-demand callers. Only the shared startup snapshot is read-only.
        var filterNames = filters ?? [];
        return new RequestPipelineSummary(startup == null ? filterNames : filterNames.AsReadOnly(),
            startup == null ? middleware : middleware.AsReadOnly())
        {
            StartupFiltersAvailable = filters != null,
            MiddlewaresAvailable = details != null,
            MiddlewareDetails = details ?? []
        };
    }

    private static List<string>? GetStartupFilters(WebApplication app)
    {
        try
        {
            var services = app.Services.GetServices<IStartupFilter>();
            var names = new List<string>(services.TryGetNonEnumeratedCount(out var count) ? count : 0);
            foreach (var filter in services)
                names.Add(filter.GetType().FullName ?? filter.GetType().Name);
            return names;
        }
        catch (Exception)
        {
            // A filter factory can fail independently of middleware discovery.
            return null;
        }
    }

    private static IReadOnlyList<MiddlewareDetail>? InspectMiddleware(WebApplication app)
    {
        var components = GetMiddlewareComponents(app);
        if (components == null) return null;
        if (components.Count == 0) return [];

        // Registrations are append-only. Later additions have no observed startup stage.
        var known = app.GetApplicationStartupReport()?.Pipeline.MiddlewareDetails;
        if (known?.Count == components.Count) return known;

        var details = new MiddlewareDetail[components.Count];
        for (var i = 0; i < details.Length; i++)
            details[i] = known != null && i < known.Count
                ? known[i]
                : new MiddlewareDetail(i + 1, GetMiddlewareName(components[i]), "Unattributed");
        return Array.AsReadOnly(details);
    }

    internal static string GetMiddlewareName(Func<RequestDelegate, RequestDelegate> component)
    {
        try
        {
            // ASP.NET Core's own binders describe their middleware type. Never format a user-supplied target.
            if (component.Target is { } target && target.GetType().DeclaringType == typeof(UseMiddlewareExtensions))
                return target.ToString() ?? target.GetType().Name;

            var method = component.Method;
            return method.DeclaringType is { } owner ? $"{owner.FullName}.{method.Name}" : method.Name;
        }
        catch (Exception)
        {
            return "Unavailable";
        }
    }
}

public record RequestPipelineSummary(IList<string> StartupFilters, IList<string> Middlewares)
{
    public bool StartupFiltersAvailable { get; init; } = true;
    public bool MiddlewaresAvailable { get; init; } = true;
    public IReadOnlyList<MiddlewareDetail> MiddlewareDetails { get; init; } = [];
}

/// <summary>One top-level registration. Order starts at one. Unattributed means no DRN stage observed the registration.</summary>
public readonly record struct MiddlewareDetail(int Order, string Name, string Stage);
