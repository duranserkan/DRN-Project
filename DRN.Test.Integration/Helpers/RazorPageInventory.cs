using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Endpoints;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace DRN.Test.Integration.Helpers;

internal sealed record RazorSelector(
    string Area, string Page, string RelativePath, string Pattern, string Access,
    bool DirectBlocked = false, bool LinkSuppressed = false, int Order = 0, string Methods = "");

internal static class RazorPageInventory
{
    internal static RazorSelector[] Discover(IServiceProvider services)
    {
        var accessor = services.GetRequiredService<IEndpointAccessor>();
        var routes = services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
        var options = services.GetRequiredService<IOptions<AuthorizationOptions>>().Value;

        List<RazorSelector> selectors = [];
        foreach (var route in routes)
        {
            var metadata = route.Metadata;
            if (metadata.GetMetadata<PageActionDescriptor>() is not { } page ||
                metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching == true)
                continue;

            var pattern = route.RoutePattern.RawText?.TrimStart('/') ??
                          throw new InvalidOperationException("Unrepresentable Razor selector.");
            if (!accessor.PageEndpointByPaths.TryGetValue(page.RelativePath, out var mapped) ||
                !mapped.EndpointByRoutePatterns.ContainsKey(route.RoutePattern.RawText!))
                throw new InvalidOperationException("Active page missing from the host accessor.");

            selectors.Add(new RazorSelector(page.AreaName ?? string.Empty, page.ViewEnginePath,
                page.RelativePath, pattern, Access(metadata, options), ExceptionPageAccessor.IsExceptionPage('/' + pattern),
                metadata.GetMetadata<ISuppressLinkGenerationMetadata>()?.SuppressLinkGeneration == true,
                route.Order, string.Join(',', metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])));
        }

        return selectors.ToArray();
    }

    internal static string Access(EndpointMetadataCollection metadata, AuthorizationOptions options)
    {
        if (metadata.GetMetadata<IAllowAnonymous>() != null) return "anonymous";

        var policies = metadata.GetOrderedMetadata<IAuthorizeData>();
        if (policies.Count == 0)
            return options.FallbackPolicy?.Requirements.OfType<MfaRequirement>().Any() == true ? "mfa" : "fallback";

        return string.Join('+', policies.Select(policy =>
        {
            // Keep one attribute's fields together. Escape names so they cannot mimic labels or separators.
            var access = string.Empty;
            var name = policy.Policy;
            if (!string.IsNullOrWhiteSpace(name))
                access = name is "anonymous" or "mfa" or "default" or "fallback" ? "policy:" + name : Uri.EscapeDataString(name);
            if (policy.Roles is { } roles)
                access += (access.Length == 0 ? "roles:" : "|roles:") + Uri.EscapeDataString(roles);
            if (access.Length == 0)
                access = MfaAuthorization.IsMfaEnforced(options) ? "mfa" : "default";
            if (policy.AuthenticationSchemes is { } schemes)
                access += "|schemes:" + Uri.EscapeDataString(schemes);
            return access;
        }));
    }
}
