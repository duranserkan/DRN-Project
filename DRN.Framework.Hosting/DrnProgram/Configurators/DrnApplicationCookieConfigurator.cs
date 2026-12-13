using DRN.Framework.Hosting.Extensions;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using DRN.Framework.SharedKernel;
using DRN.Framework.SharedKernel.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.DrnProgram.Configurators;

internal sealed record IdentityCookiePaths(PathString Login = default, PathString Logout = default, PathString AccessDenied = default);

internal static class DrnApplicationCookieConfigurator
{
    internal static void Register(IServiceCollection services)
    {
        services.AddSingleton(provider => provider.GetService<DrnPageConfigurator>()?.CookiePaths ?? new IdentityCookiePaths());
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
            .Configure<IServiceProvider>(Configure)
            .PostConfigure<IServiceProvider>(PostConfigure);
    }

    private static void Configure(CookieAuthenticationOptions cookie, IServiceProvider services)
    {
        cookie.ExpireTimeSpan = TimeSpan.FromHours(24);
        if (services.GetService<IAppSettings>() is { } settings)
        {
            cookie.ClaimsIssuer = settings.ApplicationName.ToPascalCase();
            cookie.Cookie.Name = settings.GetCookieName("Identity");
        }

        var paths = services.GetRequiredService<IdentityCookiePaths>();
        if (paths.Login.HasValue) cookie.LoginPath = paths.Login;
        if (paths.Logout.HasValue) cookie.LogoutPath = paths.Logout;
        if (paths.AccessDenied.HasValue) cookie.AccessDeniedPath = paths.AccessDenied;

        services.GetRequiredService<IOptions<DrnIdentityOptions>>().Value.ApplicationCookie.Configure?.Invoke(cookie);
    }

    private static void PostConfigure(CookieAuthenticationOptions cookie, IServiceProvider services)
    {
        var paths = services.GetRequiredService<IdentityCookiePaths>();
        var events = cookie.Events;
        events.OnRedirectToLogin = WithLiteralPath(cookie.LoginPath, paths.Login, events.OnRedirectToLogin);
        events.OnRedirectToAccessDenied = WithLiteralPath(cookie.AccessDeniedPath, paths.AccessDenied, events.OnRedirectToAccessDenied);

        var identity = services.GetRequiredService<IOptions<DrnIdentityOptions>>().Value;
        if (identity.ApplicationCookie.PreserveAccessDeniedRequestId &&
            services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(ITempDataDictionaryFactory)))
            events.PreserveAccessDeniedRequestId();
    }

    private static Func<RedirectContext<CookieAuthenticationOptions>, Task> WithLiteralPath(
        PathString path, PathString inferred, Func<RedirectContext<CookieAuthenticationOptions>, Task> redirect)
    {
        // The cookie handler compares decoded request paths for ReturnUrl. Escape only the outbound destination.
        if (path != inferred || path.Value?.Contains('%') != true) return redirect;
        var original = path.ToUriComponent();
        var escaped = DrnPageConfigurator.ToBrowserUrl(path);
        if (original == escaped) return redirect;

        return context =>
        {
            var uri = context.RedirectUri;
            var query = uri.IndexOf('?');
            if (query >= 0 && uri.AsSpan(0, query).EndsWith(original, StringComparison.Ordinal))
                context.RedirectUri = string.Concat(uri.AsSpan(0, query - original.Length), escaped, uri.AsSpan(query));
            return redirect(context);
        };
    }

    internal static void ValidateMappedPaths(IServiceProvider services, IdentityCookiePaths mapped)
    {
        if (services.GetService<IdentityCookiePaths>() is not { } inferred || inferred == mapped) return;

        // Cookie options can be cached before routing finishes. Only check paths still using an inferred value.
        var cookie = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        Validate(nameof(cookie.LoginPath), cookie.LoginPath, inferred.Login, mapped.Login);
        Validate(nameof(cookie.LogoutPath), cookie.LogoutPath, inferred.Logout, mapped.Logout);
        Validate(nameof(cookie.AccessDeniedPath), cookie.AccessDeniedPath, inferred.AccessDenied, mapped.AccessDenied);

        static void Validate(string option, PathString actual, PathString discovered, PathString final)
        {
            if (discovered.HasValue && actual == discovered && discovered != final)
                throw new ConfigurationException($"Inferred {option} '{discovered}' no longer identifies a unique GET page. Set {option} in ConfigureApplicationCookie.");
        }
    }
}
