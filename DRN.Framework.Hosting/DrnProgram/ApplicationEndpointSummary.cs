using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;

namespace DRN.Framework.Hosting.DrnProgram;

/// <summary>One mapped route selector. An empty method list means the route has no method constraint.</summary>
[IgnoreLog]
public sealed record ApplicationRouteSummary(
    string? Pattern,
    int Order,
    IReadOnlyList<string> HttpMethods,
    string? RouteName,
    string? EndpointName,
    string? Area,
    string? Page,
    string? ControllerAction)
{
    private static readonly IReadOnlyList<string> GetOnly = ["GET"];
    private static readonly IReadOnlyList<string> PostOnly = ["POST"];

    public bool SuppressMatching { get; init; }
    public bool SuppressLinkGeneration { get; init; }

    internal static ApplicationRouteSummary From(RouteEndpoint route)
    {
        var metadata = route.Metadata;
        var page = metadata.GetMetadata<PageActionDescriptor>();
        var action = metadata.GetMetadata<ControllerActionDescriptor>();
        var methods = metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
        var area = page?.AreaName;
        if (action != null)
            action.RouteValues.TryGetValue("area", out area);

        return new ApplicationRouteSummary(route.RoutePattern.RawText, route.Order, CopyMethods(methods),
            metadata.GetMetadata<IRouteNameMetadata>()?.RouteName, metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName,
            area, page?.ViewEnginePath, action == null ? null : $"{action.ControllerTypeInfo.Name}.{action.MethodInfo.Name}")
        {
            SuppressMatching = metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching == true,
            SuppressLinkGeneration = metadata.GetMetadata<ISuppressLinkGenerationMetadata>()?.SuppressLinkGeneration == true
        };
    }

    private static IReadOnlyList<string> CopyMethods(IReadOnlyList<string>? methods) => methods switch
    {
        null or [] => [],
        ["GET"] => GetOnly,
        ["POST"] => PostOnly,
        _ => [.. methods]
    };
}

/// <summary>Host routes and the separate PageFor identities and EndpointFor action labels.</summary>
[IgnoreLog]
public sealed record ApplicationEndpointSummary(
    bool IsAvailable,
    IReadOnlyList<ApplicationRouteSummary> Routes,
    IReadOnlyList<string> PageFor,
    IReadOnlyList<string> EndpointFor)
{
    private static readonly ApplicationEndpointSummary Unavailable = new(false, [], [], []);

    internal static ApplicationEndpointSummary Capture<TProgram>(IEndpointAccessor? validated)
    {
        // Reading a pending data source can build delegates and freeze route conventions.
        if (validated == null) return Unavailable;

        try
        {
            var endpoints = validated.Endpoints;
            var routes = new List<ApplicationRouteSummary>(endpoints.Count);
            for (var i = 0; i < endpoints.Count; i++)
                if (endpoints[i] is RouteEndpoint route)
                    routes.Add(ApplicationRouteSummary.From(route));

            var pages = HostedPagesAttribute<TProgram>.GetProgramPages()?.ToArray() ?? [];
            var actions = validated.ApiEndpoints;
            var labels = new string[actions.Count];
            for (var i = 0; i < actions.Count; i++)
                labels[i] = actions[i].EndpointName;
            Array.Sort(pages, StringComparer.Ordinal);
            Array.Sort(labels, StringComparer.Ordinal);
            return new ApplicationEndpointSummary(true, routes.AsReadOnly(), Array.AsReadOnly(pages), Array.AsReadOnly(labels));
        }
        catch (Exception)
        {
            // Optional host metadata must not turn a successful validation into a startup failure.
            return Unavailable;
        }
    }
}
