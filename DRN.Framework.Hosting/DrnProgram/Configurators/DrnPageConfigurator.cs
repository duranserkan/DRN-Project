using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.DrnProgram.Configurators;

internal sealed class DrnPageConfigurator(IServiceProvider provider) : IConfigureOptions<DrnPageOptions>
{
    private readonly Lazy<(DrnPageOptions Pages, IdentityCookiePaths Cookies)> _defaults = new(() => DiscoverDefaults(provider));

    // MFA reads the final cookie options. Cookie discovery must never resolve IOptions<DrnPageOptions> in return.
    internal IdentityCookiePaths CookiePaths => _defaults.Value.Cookies;

    internal static void Register<TProgram>(IServiceCollection services, Action<DrnPageOptions> configure)
    {
        if (HostedPagesAttribute<TProgram>.GetProgramPages() is { } paths)
            services.Configure<DrnPageOptions>(options => options.AppPages = paths);

        services.AddSingleton<DrnPageConfigurator>();
        services.AddSingleton<IConfigureOptions<DrnPageOptions>>(sp => sp.GetRequiredService<DrnPageConfigurator>());
        services.Configure(configure);
    }

    public void Configure(DrnPageOptions options) => options.UseDefaults(_defaults.Value.Pages);

    private static (DrnPageOptions Pages, IdentityCookiePaths Cookies) DiscoverDefaults(IServiceProvider services)
    {
        var defaults = new DrnPageOptions();
        var mvc = services.GetService<IActionDescriptorCollectionProvider>();
        var descriptors = mvc?.ActionDescriptors.Items.OfType<PageActionDescriptor>() ?? [];
        var cookies = Resolve(services, defaults, descriptors.Select(page => (page, GetTemplate(page))), mapped: null);
        return (defaults, cookies);
    }

    internal static PageEndpoint[] ResolvePages(IServiceProvider services, IReadOnlyList<Endpoint> endpoints)
    {
        var mappedPages = PageEndpoint.Collect(endpoints);
        var pages = services.GetService<IOptions<DrnPageOptions>>()?.Value;
        if (pages == null) return mappedPages;

        var routes = mappedPages.SelectMany(page => page.Endpoints.Select(route => (page.ActionDescriptor, GetTemplate(route))));
        var cookies = Resolve(services, pages, routes, endpoints);
        DrnApplicationCookieConfigurator.ValidateMappedPaths(services, cookies);
        if (pages.MfaRedirection.Enabled && !pages.MfaRedirection.HasMfaDestinations)
            throw ExceptionFor.Configuration(MfaRedirectionConfig.MissingDestinationsMessage);
        return mappedPages;
    }

    private static string? GetTemplate(PageActionDescriptor page) =>
        page.AttributeRouteInfo is { SuppressLinkGeneration: false, SuppressPathMatching: false } route ? route.Template : null;

    private static string? GetTemplate(RouteEndpoint route) =>
        route.Metadata.GetMetadata<ISuppressLinkGenerationMetadata>()?.SuppressLinkGeneration == true || !MatchesGet(route)
            ? null : route.RoutePattern.RawText;

    private static bool MatchesGet(RouteEndpoint route) =>
        route.Metadata.GetMetadata<ISuppressMatchingMetadata>()?.SuppressMatching != true &&
        (route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is not { Count: > 0 } methods ||
         methods.Contains(HttpMethods.Get, StringComparer.OrdinalIgnoreCase));

    private readonly record struct PageSelection(string Option, RazorPageSelection Page, Type Model, bool RequiresLinkGeneration = false);

    private static IdentityCookiePaths Resolve(IServiceProvider services, DrnPageOptions pages,
        IEnumerable<(PageActionDescriptor Page, string? Template)> routes, IReadOnlyList<Endpoint>? mapped)
    {
        var selections = new List<PageSelection>
        {
            new(nameof(pages.BadRequestPage), pages.BadRequest, typeof(BadRequestPageModel)),
            new(nameof(pages.NotFoundPage), pages.NotFound, typeof(NotFoundPageModel)),
            new(nameof(pages.ServerErrorPage), pages.ServerError, typeof(ServerErrorPageModel)),
            new(nameof(pages.TooManyRequestsPage), pages.TooManyRequests, typeof(TooManyRequestsPageModel))
        };

        // Resolving the view service here would recursively request the page options being configured.
        if (services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IdentityConfirmationViews)))
        {
            if (pages.Confirmation.FormPage is { } formPage)
                selections.Add(new("Confirmation.FormPage", new(formPage), typeof(ConfirmEmailPageModel<>), RequiresLinkGeneration: true));
            if (pages.Confirmation.ResetPasswordPage is { } resetPage)
                selections.Add(new("Confirmation.ResetPasswordPage", new(resetPage), typeof(PageModel), RequiresLinkGeneration: true));
            selections.Add(new($"{nameof(pages.Confirmation)}.{nameof(pages.Confirmation.ResultPage)}",
                pages.Confirmation.Result, typeof(ConfirmationResultModel)));
        }

        var viewEngine = new Lazy<IRazorViewEngine?>(() => services.GetService<IRazorViewEngine>());
        var byPath = routes.ToLookup(route => route.Page.RelativePath, StringComparer.Ordinal);
        foreach (var (option, page, model, requiresLinkGeneration) in selections)
        {
            if (page is not { IsConfigured: true, Name: { } name }) continue;

            var path = $"/Pages{name}.cshtml";
            if (!byPath.Contains(path))
                throw ExceptionFor.Configuration($"Configured {option} '{name}' could not be found at '{path}'.");
            if (mapped != null && requiresLinkGeneration && byPath[path].All(route => route.Template == null))
                throw ExceptionFor.Configuration($"Configured {option} '{name}' requires a mapped GET route that allows link generation.");

            var declaredModel = GetModel(byPath[path].First().Page, viewEngine, option);
            if (declaredModel != null && !model.IsAssignableFrom(declaredModel) &&
                !(model.IsGenericTypeDefinition && DerivesFrom(declaredModel, model)))
                throw ExceptionFor.Configuration(
                    $"Configured {option} '{name}' uses model '{declaredModel.Name}', which must derive from '{model.Name}'.");
        }

        selections.RemoveAll(selection => selection.Page.IsConfigured);

        var candidates = DiscoverCandidates(byPath, viewEngine);

        // Multiple MVC candidates remain unset until the host chooses one or the mapped routes disambiguate them.
        foreach (var (option, page, model, _) in selections)
        {
            var matches = candidates.Where(candidate => model.IsAssignableFrom(candidate.Model)).Take(2).ToArray();
            if (mapped != null && matches.Length > 1)
                throw ExceptionFor.Configuration(
                    $"Both '{matches[0].Name}' and '{matches[1].Name}' use {model.Name}. Set {option} in ConfigurePages to choose a page or null to disable it.");
            page.Name = matches.Length == 1 ? matches[0].Name : null;
        }

        ResolveMfaRoutes(pages.MfaRedirection, candidates, mapped);
        return new IdentityCookiePaths(
            CookiePath(model => model.IsDefined(typeof(IdentityLoginPageAttribute), inherit: true)),
            CookiePath(model => model.IsDefined(typeof(IdentityLogoutPageAttribute), inherit: true)),
            CookiePath(typeof(AccessDeniedPageModel).IsAssignableFrom));

        PathString CookiePath(Func<Type, bool> matches) =>
            FindRoute(candidates, matches, mapped, out _) ?? PathString.Empty;
    }

    private static List<PageCandidate> DiscoverCandidates(
        ILookup<string, (PageActionDescriptor Page, string? Template)> byPath, Lazy<IRazorViewEngine?> viewEngine)
    {
        var candidates = new List<PageCandidate>();
        foreach (var group in byPath)
        {
            var path = group.Key;
            if (!path.StartsWith("/Pages/", StringComparison.Ordinal) || !path.EndsWith(".cshtml", StringComparison.Ordinal))
                continue;

            var name = path["/Pages".Length..^".cshtml".Length];
            if (!DrnPageOptions.IsValidPageName(name)) continue;
            if (GetModel(group.First().Page, viewEngine) is { } declaredModel)
                candidates.Add(new(name, declaredModel, StaticPaths(group.Select(route => route.Template))));
        }

        return candidates;
    }

    private static void ResolveMfaRoutes(MfaRedirectionConfig navigation, List<PageCandidate> candidates, IReadOnlyList<Endpoint>? mapped)
    {
        // Redirects need browser paths. The other options use Razor names for server-side rendering.
        var mfa = navigation.DiscoveredRoutes ??= new();
        mfa.Setup = FindMfaRoute(typeof(EnableAuthenticatorPageModel<>), out var setupConflict);
        mfa.Challenge = FindMfaRoute(typeof(LoginWith2FaPageModel<>), out var challengeConflict);
        mfa.SetupPageName = FindPageName(candidates, static type => DerivesFrom(type, typeof(EnableAuthenticatorPageModel<>)));
        mfa.ChallengePageName = FindPageName(candidates, static type => DerivesFrom(type, typeof(LoginWith2FaPageModel<>)));
        mfa.LoginPageName = FindPageName(candidates, static model => model.IsDefined(typeof(IdentityLoginPageAttribute), inherit: true));
        mfa.LogoutPageName = FindPageName(candidates, static model => model.IsDefined(typeof(IdentityLogoutPageAttribute), inherit: true));
        if (!navigation.Enabled) return;
        if (setupConflict != null && navigation.MfaSetupUrl == null)
            throw AmbiguousRoute(nameof(navigation.MfaSetupUrl), setupConflict);
        if (challengeConflict != null && navigation.MfaLoginUrl == null)
            throw AmbiguousRoute(nameof(navigation.MfaLoginUrl), challengeConflict);

        string? FindMfaRoute(Type model, out string? conflict) =>
            FindRoute(candidates, type => DerivesFrom(type, model), mapped, out conflict) is { } path ? ToBrowserUrl(path) : null;
    }

    private static string? FindPageName(List<PageCandidate> candidates, Func<Type, bool> matchesModel)
    {
        PageCandidate? match = null;
        foreach (var candidate in candidates)
        {
            if (!matchesModel(candidate.Model)) continue;
            if (match != null) return null;
            match = candidate;
        }
        return match?.Name;
    }

    // Route literals are decoded text. PathString otherwise treats a literal %HH as an existing escape.
    internal static string ToBrowserUrl(PathString path) => new PathString(path.Value?.Replace("%", "%25")).ToUriComponent();

    private static ConfigurationException AmbiguousRoute(string option, string path) =>
        ExceptionFor.Configuration($"Multiple endpoints accept GET at '{path}'. Set MfaRedirection.{option} to a unique browser path in ConfigurePages.");

    private sealed record PageCandidate(string Name, Type Model, string[] Paths);

    private static string[] StaticPaths(IEnumerable<string?> templates) => templates.OfType<string>()
        .Where(template => !template.Contains('{') && !template.Contains('}'))
        .Select(template => template.StartsWith('/') ? template : "/" + template)
        .Where(DrnPageOptions.IsValidAppPage)
        .DistinctBy(path => path.TrimEnd('/'), StringComparer.OrdinalIgnoreCase).ToArray();

    private static PathString? FindRoute(List<PageCandidate> candidates, Func<Type, bool> matchesModel,
        IReadOnlyList<Endpoint>? mapped, out string? conflict)
    {
        conflict = null;
        var matches = candidates.Where(page => matchesModel(page.Model)).Take(2).ToArray();
        if (matches.Length != 1 || matches[0].Paths.Length != 1) return null;

        var candidate = matches[0];
        var path = candidate.Paths[0];
        if (mapped == null)
        {
            if (candidates.Any(page => page != candidate && page.Paths.Contains(path, StringComparer.OrdinalIgnoreCase)))
                return null;
            return new PathString(path);
        }

        // Routing evaluates each selector, including inbound-only aliases of the same page.
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var matchCount = mapped.OfType<RouteEndpoint>()
            .Where(route => MatchesLiteral(route.RoutePattern, segments) && MatchesGet(route))
            .Take(2).Count();
        if (matchCount > 1) conflict = path;
        if (matchCount != 1) return null;
        return new PathString(path);
    }

    private static bool MatchesLiteral(RoutePattern pattern, string[] segments)
    {
        if (pattern.PathSegments.Count != segments.Length) return false;
        for (var i = 0; i < segments.Length; i++)
            if (pattern.PathSegments[i].Parts is not [RoutePatternLiteralPart part] ||
                !part.Content.Equals(segments[i], StringComparison.OrdinalIgnoreCase))
                return false;
        return true;
    }

    private static bool DerivesFrom(Type model, Type genericModel)
    {
        for (var current = model; current != null; current = current.BaseType)
            if (current.IsGenericType && current.GetGenericTypeDefinition() == genericModel)
                return true;
        return false;
    }

    private static Type? GetModel(PageActionDescriptor descriptor, Lazy<IRazorViewEngine?> viewEngine, string? option = null)
    {
        if (descriptor is CompiledPageActionDescriptor { ModelTypeInfo: { } model })
            return model.AsType();

        if (viewEngine.Value is not { } engine) return null;
        var path = descriptor.RelativePath;
        var view = engine.GetView(null, path, isMainPage: true).View;
        if (view == null && option != null)
            throw ExceptionFor.Configuration($"Configured {option} could not be resolved by the Razor view engine at '{path}'.");
        return view is RazorView { RazorPage: Page page } ? PageUtils.GetDeclaredModelType(page) : null;
    }
}
