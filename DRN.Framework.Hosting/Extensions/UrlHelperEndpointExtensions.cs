using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.Mvc;

namespace DRN.Framework.Hosting.Extensions;

public static class UrlHelperEndpointExtensions
{
    /// <summary>
    /// Generates a request-aware URL using the endpoint's initialized MVC action metadata.
    /// Route values supply parameters and query values. The target action owns the area.
    /// </summary>
    /// <exception cref="ConfigurationException">MVC action metadata is missing or ambiguous.</exception>
    /// <exception cref="InvalidOperationException">MVC cannot generate a URL for the supplied values.</exception>
    public static string Endpoint(this IUrlHelper urlHelper, ApiEndpoint endpoint, object? values = null)
    {
        ArgumentNullException.ThrowIfNull(urlHelper);
        var (action, routeValues) = EndpointActionMetadata.Resolve(endpoint, values);
        return urlHelper.Action(action.ActionName, action.ControllerName, routeValues)
            ?? throw new InvalidOperationException($"Could not generate a URL for endpoint '{endpoint.EndpointName}'.");
    }
}
