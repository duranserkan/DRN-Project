using DRN.Framework.Hosting.Extensions;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using DRN.Framework.SharedKernel;
using DRN.Framework.SharedKernel.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.DrnProgram.Configurators;

internal sealed record IdentityCookiePaths(PathString Login = default, PathString Logout = default, PathString AccessDenied = default);

internal static class DrnApplicationCookieConfigurator
{
    internal static void Register(IServiceCollection services)
    {
        // Apply the default before host settings, even when ConfigureApplicationCookie ran first.
        services.Insert(0, ServiceDescriptor.Singleton<IConfigureOptions<CookieAuthenticationOptions>>(
            new ConfigureNamedOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme,
                static options => options.Cookie.SameSite = SameSiteMode.Strict)));
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme)
            .Configure<IServiceProvider>((cookie, provider) => ConfigureTransport(cookie, provider, DrnCookiePurpose.Challenge));
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.TwoFactorRememberMeScheme)
            .Configure<IServiceProvider>((cookie, provider) => ConfigureTransport(cookie, provider, DrnCookiePurpose.RememberClient));
        services.AddSingleton(provider =>
        {
            if (provider.GetService<DrnPageConfigurator>()?.CookiePaths is not { } paths) return new IdentityCookiePaths();
            return new IdentityCookiePaths(Copy(paths.Login), Copy(paths.Logout), Copy(paths.AccessDenied));
        });
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
            .Configure<IServiceProvider>(Configure)
            .PostConfigure<IServiceProvider>(PostConfigure);

        // Give each inferred path its own string so ValidateMappedPaths can recognize a host override using the same literal.
        static PathString Copy(PathString path) => path.HasValue ? new PathString(new string(path.Value.AsSpan())) : path;
    }

    private static void Configure(CookieAuthenticationOptions cookie, IServiceProvider services)
    {
        cookie.ExpireTimeSpan = TimeSpan.FromHours(24);
        ConfigureTransport(cookie, services, DrnCookiePurpose.Identity);

        var paths = services.GetRequiredService<IdentityCookiePaths>();
        if (paths.Login.HasValue) cookie.LoginPath = paths.Login;
        if (paths.Logout.HasValue) cookie.LogoutPath = paths.Logout;
        if (paths.AccessDenied.HasValue) cookie.AccessDeniedPath = paths.AccessDenied;

        services.GetRequiredService<IOptions<DrnIdentityOptions>>().Value.ApplicationCookie.Configure?.Invoke(cookie);
    }

    private static void ConfigureTransport(CookieAuthenticationOptions cookie, IServiceProvider services, DrnCookiePurpose purpose)
    {
        var settings = services.GetService<IAppSettings>();
        var host = services.GetService<IHostEnvironment>();
        if (settings != null)
        {
            if (purpose == DrnCookiePurpose.Identity) cookie.ClaimsIssuer = settings.ApplicationName.ToPascalCase();
            if (purpose == DrnCookiePurpose.Identity || host != null) cookie.Cookie.Name = settings.GetCookieName(purpose.ToString());
        }
        if (host == null || (settings?.IsDevelopmentEnvironment ?? host.IsDevelopment())) return;
        cookie.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        cookie.CookieManager ??= new HostCookieManager(cookie);
    }

    // A custom manager can batch unrelated cookies with the same mutable options.
    internal static bool IsTicketOnlyManager(ICookieManager manager) =>
        manager is HostCookieManager || manager.GetType() == typeof(ChunkingCookieManager);

    // Forwarded prefixes and transport policies can vary. RFC 6265bis __Host- cookies require Secure, Path=/, and no Domain.
    private sealed class HostCookieManager(CookieAuthenticationOptions configuration) : ICookieManager
    {
        private sealed class PrefixedCookieName(string originalName, string prefixedName)
        {
            internal string OriginalName { get; } = originalName;
            internal string PrefixedName { get; } = prefixedName;
        }

        private readonly ChunkingCookieManager _cookies = new();
        private volatile PrefixedCookieName? _cachedPrefixedName;

        private string Name(HttpContext context, string key, CookieOptions? options = null)
        {
            var cookie = configuration.Cookie;
            var isSecure = cookie.SecurePolicy == CookieSecurePolicy.Always ||
                           (cookie.SecurePolicy == CookieSecurePolicy.SameAsRequest && context.Request.IsHttps);
            if (!isSecure ||
                context.Request.PathBase.HasValue ||
                !string.IsNullOrEmpty(cookie.Domain) ||
                cookie.Path is not (null or "" or "/") ||
                key.StartsWith("__Host-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("__Secure-", StringComparison.OrdinalIgnoreCase))
                return key;

            if (options is { Secure: false } or { Path: not "/" } || !string.IsNullOrEmpty(options?.Domain))
                throw ExceptionFor.Configuration("Configure the cookie path, domain and secure policy on the scheme before issuing a __Host- cookie.");

            var cached = _cachedPrefixedName;
            if (cached != null && string.Equals(cached.OriginalName, key, StringComparison.Ordinal))
                return cached.PrefixedName;

            var prefixed = $"__Host-{key}";
            _cachedPrefixedName = new PrefixedCookieName(key, prefixed);
            return prefixed;
        }

        public string? GetRequestCookie(HttpContext context, string key) => _cookies.GetRequestCookie(context, Name(context, key));
        public void AppendResponseCookie(HttpContext context, string key, string? value, CookieOptions options) =>
            _cookies.AppendResponseCookie(context, Name(context, key, options), value, options);
        public void DeleteCookie(HttpContext context, string key, CookieOptions options) =>
            _cookies.DeleteCookie(context, Name(context, key, options), options);
    }

    private static void PostConfigure(CookieAuthenticationOptions cookie, IServiceProvider services)
    {
        IdentityApplicationCookieHandler.EnableApplicationLax(cookie);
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
            if (discovered.HasValue && ReferenceEquals(actual.Value, discovered.Value) && discovered != final)
                throw ExceptionFor.Configuration($"Inferred {option} '{discovered}' no longer identifies a unique GET page. Set {option} in ConfigureApplicationCookie.");
        }
    }
}
