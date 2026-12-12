using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;

namespace DRN.Framework.Hosting.Endpoints;

public class PageEndpoint
{
    internal static PageEndpoint[] Collect(IReadOnlyList<Endpoint> endpoints) => endpoints.OfType<RouteEndpoint>()
        .Where(route => route.RoutePattern.RawText != null && route.Metadata.GetMetadata<PageActionDescriptor>() != null)
        .GroupBy(route => route.Metadata.GetRequiredMetadata<PageActionDescriptor>().RelativePath, StringComparer.Ordinal)
        .Select(group => new PageEndpoint(group.ToArray()))
        .ToArray();

    public PageEndpoint(RouteEndpoint[] endpoints)
    {
        Endpoints = endpoints;
        PrimaryEndpoint = endpoints[0];
        PageRoute = PrimaryEndpoint.Metadata.GetMetadata<PageRouteMetadata>()!;
        ActionDescriptor = PrimaryEndpoint.Metadata.GetMetadata<PageActionDescriptor>()!;
        RouteName = PrimaryEndpoint.Metadata.GetMetadata<RouteNameMetadata>()!;
        RouteDiagnostics = PrimaryEndpoint.Metadata.GetMetadata<IRouteDiagnosticsMetadata>()!;
        var patterns = new Dictionary<string, RouteEndpoint>(StringComparer.Ordinal);
        foreach (var endpoint in endpoints)
        {
            var pattern = endpoint.RoutePattern.RawText!;
            if (!patterns.TryAdd(pattern, endpoint))
                throw new ConfigurationException($"Razor page '{ActionDescriptor.RelativePath}' has duplicate route pattern '{pattern}'. Remove the duplicate selector.");
        }
        EndpointByRoutePatterns = patterns;
        PrimaryRelativePath = PrimaryEndpoint.RoutePattern.RawText!;
    }

    public RouteEndpoint[] Endpoints { get; }
    public RouteEndpoint PrimaryEndpoint { get; }
    public PageRouteMetadata PageRoute { get; }
    public PageActionDescriptor ActionDescriptor { get; }
    public RouteNameMetadata RouteName { get; }
    public IRouteDiagnosticsMetadata RouteDiagnostics { get; }
    public IReadOnlyDictionary<string, RouteEndpoint> EndpointByRoutePatterns { get; }
    public string PrimaryRelativePath { get; }
}
