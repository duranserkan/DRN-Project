using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Endpoints;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace DRN.Test.Integration.Tests.Browser;

internal sealed record BrowserSelector(
    string Host, string Environment, string Area, string Page, string RelativePath, string Pattern, string Access,
    bool DirectBlocked, bool LinkSuppressed, int Order, string Methods);

internal static class BrowserInventory
{
    internal static BrowserSelector[] Discover(IServiceProvider services, string host, string environment)
    {
        var accessor = services.GetRequiredService<IEndpointAccessor>();
        var routes = services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToArray();
        var options = services.GetRequiredService<IOptions<AuthorizationOptions>>().Value;
        if (host == "Sample" && services.GetRequiredService<IOptions<DrnPageOptions>>().Value.Confirmation.ResultPage !=
            Get.Page.User.ConfirmationResult)
            throw new InvalidOperationException("The confirmation POST no longer renders the expected Razor Page.");
        if (host == "Nexus" && !routes.Any(route => route.RoutePattern.RawText?.TrimStart('/') == "Api/Status" &&
                route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("GET") == true))
            throw new InvalidOperationException("Nexus endpoint discovery did not initialize.");

        List<BrowserSelector> selectors = [];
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

            selectors.Add(new BrowserSelector(host, environment, page.AreaName ?? string.Empty, page.ViewEnginePath,
                page.RelativePath, pattern, Access(metadata, options), ExceptionPageAccessor.IsExceptionPage('/' + pattern),
                metadata.GetMetadata<ISuppressLinkGenerationMetadata>()?.SuppressLinkGeneration == true,
                route.Order, string.Join(',', metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])));
        }

        if (host == "Sample" && !selectors.Any(page => page is { Page: "/HomeAnonymous", Pattern: "" }))
            throw new InvalidOperationException("Sample endpoint discovery did not initialize.");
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
