using DRN.Framework.Hosting.Controllers;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.DrnProgram.Configurators;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Hosting.Middlewares.ApiErrors;
using DRN.Framework.SharedKernel.Json;
using DRN.Framework.Utils.DependencyInjection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace DRN.Framework.Hosting;

public static class HostingModule
{
    public static IServiceCollection AddDrnHosting(this IServiceCollection sc, DrnProgramSwaggerOptions options, IConfiguration configuration)
    {
        //https://andrewlock.net/extending-the-shutdown-timeout-setting-to-ensure-graceful-ihostedservice-shutdown/
        //https://learn.microsoft.com/en-us/dotnet/core/extensions/options
        sc.Configure<HostOptions>(configuration.GetSection("HostOptions"));
        sc.AddOptions<DrnPageOptions>()
            .Configure<IServiceProvider>((pages, services) =>
                pages.MfaRedirection.CookiePaths = new(() => DrnSecurityConfigurator.GetApplicationCookiePaths(services)))
            // DrnProgramBase validates discovered destinations once routing has been finalized.
            .Validate(options => !options.MfaRedirection.Enabled || options.MfaRedirection.DiscoveredRoutes != null || options.MfaRedirection.HasMfaDestinations,
                MfaRedirectionConfig.MissingDestinationsMessage)
            .Validate(options => !options.MfaRedirection.Enabled || options.MfaRedirection.HasAccountPaths,
                MfaRedirectionConfig.MissingPathsMessage)
            .Validate(options => options.AppPages != null && options.AppPages.All(DrnPageOptions.IsValidAppPage),
                "AppPages must contain application paths such as / or /Dashboard, without a query or fragment.")
            .Validate(options => !options.MfaRedirection.Enabled || options.MfaRedirection.GetRedirectPaths(options.AppPages ?? []).Any(),
                "MfaRedirection requires at least one path in AppPages other than login and logout.")
            .Validate(options => DrnPageOptions.IsValidFaviconUrl(options.FaviconUrl),
                "FaviconUrl must be an application-root-relative asset path, such as /images/icon.svg, or null.")
            .Validate(options => DrnPageOptions.IsValidPageName(options.BadRequestPage),
                "BadRequestPage must be a Razor page name such as /BadRequest, without .cshtml, or null.")
            .Validate(options => DrnPageOptions.IsValidPageName(options.ServerErrorPage),
                "ServerErrorPage must be a Razor page name such as /Errors/Server, without .cshtml, or null.")
            .Validate(options => DrnPageOptions.IsValidPageName(options.NotFoundPage),
                "NotFoundPage must be a Razor page name such as /NotFound, without .cshtml, or null.")
            .Validate(options => DrnPageOptions.IsValidPageName(options.TooManyRequestsPage),
                "TooManyRequestsPage must be a Razor page name such as /TooManyRequests, without .cshtml, or null.")
            .ValidateOnStart();
        sc.ConfigureHttpJsonOptions(jsonOptions => JsonConventions.SetJsonDefaults(jsonOptions.SerializerOptions));
        sc.AddOptions<DrnApiErrorOptions>()
            .Validate(apiOptions => apiOptions.PathPrefixes != null && apiOptions.PathPrefixes.All(DrnApiErrorOptions.IsValidPrefix),
                "API path prefixes must be absolute application paths such as /Api, without a trailing slash, query, or fragment.")
            .ValidateOnStart();
        sc.AddOptions<MvcOptions>().Configure<DrnAppFeatures>((mvcOptions, features) =>
        {
            mvcOptions.Filters.AddService<DrnApiProblemDetailsFilter>(int.MaxValue);
            mvcOptions.Conventions.Add(new ClientErrorRequestSizeConvention(features.ClientErrorMaxRequestBodyBytes));
        });
        sc.AddLogging();
        sc.AddEndpointsApiExplorer();
        sc.AddHttpContextAccessor();

        sc.AddServicesWithAttributes();
        sc.AddProblemDetails();
        if (options.AddSwagger)
            sc.AddSwaggerGen(options.ConfigureSwaggerGenOptions);

        return sc;
    }
}
