using System.Collections.Frozen;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Consent;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Extensions;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.CookiePolicy;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using NetEscapades.AspNetCore.SecurityHeaders.Headers;
using NetEscapades.AspNetCore.SecurityHeaders.Infrastructure;
using HeaderNames = Microsoft.Net.Http.Headers.HeaderNames;

namespace DRN.Framework.Hosting.DrnProgram.Configurators;

internal static class DrnSecurityConfigurator
{
    private static readonly object ReplacementHtmlKey = new();

    internal static void ConfigureIdentityClaims(IdentityOptions options, AuthenticationClaimConfig claims)
    {
        options.ClaimsIdentity.UserIdClaimType = claims.Subject.Type;
        options.ClaimsIdentity.UserNameClaimType = claims.Name.Type;
        options.ClaimsIdentity.EmailClaimType = claims.Email.Type;
        options.ClaimsIdentity.RoleClaimType = claims.Roles.Type;
    }

    internal static void AddAntiforgery(IServiceCollection services, IAppSettings appSettings)
    {
        services.AddAntiforgery(options =>
        {
            options.Cookie.Name = appSettings.GetCookieName(nameof(DrnCookiePurpose.Antiforgery));
            options.Cookie.IsEssential = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.Cookie.HttpOnly = true;
        });
    }

    internal static void ConfigureDefaultSecurityHeaders(HeaderPolicyCollection policies, IAppSettings appSettings,
        Action<CspBuilder> configureDefaultCsp)
    {
        var referrerPolicy = new IdentityReferrerPolicy();
        policies[referrerPolicy.Header] = referrerPolicy;
        var policyCollection = policies.RemoveServerHeader()
            .AddFrameOptionsDeny()
            .AddContentTypeOptionsNoSniff()
            .AddContentSecurityPolicy(configureDefaultCsp)
            .AddCrossOriginOpenerPolicy(x => x.SameOrigin())
            .AddCrossOriginEmbedderPolicy(builder => builder.Credentialless())
            .AddCrossOriginResourcePolicy(builder => builder.SameSite())
            .AddPermissionsPolicy(builder =>
            {
                builder.AddDefaultSecureDirectives();
                builder.AddFullscreen().Self();
            });

        if (!appSettings.IsDevelopmentEnvironment)
        {
            // Keep preload disabled: certificate renewal/recovery must remain under the application's control.
            // https://hstspreload.org/ preload can be risky.
            // Monitor proactively, automate renewal, and test staging first.
            // Keep an emergency response plan to deploy a certificate fix in < 5 min (e.g., via CI/CD or infra-as-code).
            policyCollection.AddStrictTransportSecurity(63072000, true, false);
        }
    }

    private sealed class IdentityReferrerPolicy() : ReferrerPolicyHeader("strict-origin-when-cross-origin")
    {
        protected override string GetValue(HttpContext context)
        {
            var endpoint = context.GetEndpoint();
            // Routing's method-rejection endpoint has no action metadata, including on custom confirmation routes.
            var rejectedQuery = endpoint is not null and not RouteEndpoint && context.Request.QueryString.HasValue;
            return rejectedQuery || endpoint?.Metadata.GetMetadata<INoReferrerMetadata>() != null
                ? "no-referrer"
                : base.GetValue(context);
        }
    }

    internal static void ConfigureDefaultCsp(CspBuilder builder, Action<CspBuilder> configureDefaultCspBase)
    {
        configureDefaultCspBase(builder);
        builder.AddScriptSrc().WithNonce();
    }

    internal static void ConfigureDefaultCspBase(CspBuilder builder)
    {
        builder.AddDefaultSrc().None();
        builder.AddBaseUri().Self();
        builder.AddFormAction().Self();

        builder.AddObjectSrc().None();
        builder.AddFrameAncestors().None();
        builder.AddScriptSrcAttr().None();
        builder.AddStyleSrc().Self().WithNonce();
        builder.AddStyleSrcAttr().UnsafeInline();
        builder.AddImgSrc().Self().Data();
        builder.AddConnectSrc().Self();
        builder.AddFontSrc().Self().Data();
        builder.AddMediaSrc().Self();
        builder.AddManifestSrc().Self();
        builder.AddWorkerSrc().Self().Blob();
    }

    internal static void ConfigureSecurityHeaderPolicyBuilder(SecurityHeaderPolicyBuilder builder, HeaderPolicyCollection sharedHeaders,
        DrnProgramSwaggerOptions swaggerOptions, Action<CspBuilder> configureDefaultCspBase,
        Action<CspBuilder> configureDefaultCsp, Action<DrnCspOptions> configureCspPolicies)
    {
        // Keep host overrides on every named policy and build only the CSP that varies.
        sharedHeaders.Remove(HeaderNames.ContentSecurityPolicy);
        builder.AddPolicy(CspFor.CspPolicySelf, BuildPolicy(configureDefaultCspBase, csp => csp.AddScriptSrc().Self()));
        builder.AddPolicy(CspFor.CspPolicySwagger, BuildPolicy(configureDefaultCspBase, csp =>
        {
            csp.AddScriptSrc().Self();
            // Swagger renders inline SVG styles. Replace the nonce directive so unsafe-inline is effective.
            csp.AddStyleSrc().Self().UnsafeInline();
        }));
        builder.AddPolicy(CspFor.CspPolicyInline, BuildPolicy(configureDefaultCspBase, csp => csp.AddScriptSrc().Self().UnsafeInline()));

        var options = new DrnCspOptions();
        configureCspPolicies(options);
        var custom = options.Policies.ToFrozenDictionary(pair => pair.Key,
            pair => (IReadOnlyHeaderPolicyCollection)BuildPolicy(configureDefaultCsp, pair.Value), StringComparer.Ordinal);

        builder.SetPolicySelector(x =>
            ResolveCsp(x.HttpContext, swaggerOptions.SwaggerUIPathPrefix, x.ConfiguredPolicies, custom) ?? x.DefaultPolicy);

        HeaderPolicyCollection BuildPolicy(Action<CspBuilder> configureBase, Action<CspBuilder> configure) =>
            sharedHeaders.Copy().AddContentSecurityPolicy(csp =>
            {
                configureBase(csp);
                configure(csp);
            });
    }

    internal static void MarkReplacementHtml(HttpContext context)
    {
        context.Items.Remove(CspFor.CspPolicyName);
        // An endpoint's OnStarting callback can select a policy again before security headers run.
        context.Items[ReplacementHtmlKey] = true;
    }

    internal static IReadOnlyHeaderPolicyCollection? ResolveCsp(HttpContext context, PathString? swaggerPrefix,
        IReadOnlyDictionary<string, IReadOnlyHeaderPolicyCollection> policies,
        IReadOnlyDictionary<string, IReadOnlyHeaderPolicyCollection> custom)
    {
        if (swaggerPrefix is { } prefix && context.Request.Path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase))
            return policies.GetValueOrDefault(CspFor.CspPolicySwagger);

        if (!context.Items.TryGetValue(CspFor.CspPolicyName, out var selection) || selection is not string name ||
            context.Items.ContainsKey(ReplacementHtmlKey))
            return null;

        // Only explicit CSP registrations can be selected through request items.
        return name is CspFor.CspPolicySelf or CspFor.CspPolicyInline
            ? policies.GetValueOrDefault(name)
            : custom.GetValueOrDefault(name);
    }

    internal static void ConfigureCookiePolicy(CookiePolicyOptions options, IAppSettings appSettings)
    {
        // https://learn.microsoft.com/en-us/aspnet/core/security/gdpr
        options.HttpOnly = HttpOnlyPolicy.None; // Consent cookies are script-readable under strict CSP.
        options.MinimumSameSitePolicy = SameSiteMode.Strict;
        options.Secure = appSettings.IsDevelopmentEnvironment ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;

        options.ConsentCookieValue = ConsentCookie.EncodedDefaultValue;
        // The default cookie name (.AspNet.Consent) exposes the server.
        options.ConsentCookie.Name = appSettings.GetCookieName(nameof(DrnCookiePurpose.CookieConsent));
        options.CheckConsentNeeded = _ => true; // User consent is required for non-essential cookies.
    }

    internal static void ConfigureCookieTempDataProvider(CookieTempDataProviderOptions options)
    {
        // https://learn.microsoft.com/en-us/aspnet/core/fundamentals/app-state
        options.Cookie.HttpOnly = true;
        options.Cookie.IsEssential = true;
    }

    internal static void ConfigureSecurityStampValidatorOptions(SecurityStampValidatorOptions options, AuthenticationClaimConfig claims)
    {
        var previous = options.OnRefreshingPrincipal;
        options.OnRefreshingPrincipal = async context =>
        {
            var current = context.CurrentPrincipal
                          ?? throw new System.Security.SecurityException("Cannot renew without an original principal.");
            // Snapshot before a host callback can change either principal.
            var original = previous == null && MfaClaimPreservation.CanPreserveDirectly(current, context.NewPrincipal)
                ? current
                : MfaClaimPreservation.CopyPrincipal(current);
            if (previous != null)
                await previous(context);
            if (context.NewPrincipal is not { } renewed || !MfaClaimPreservation.Preserve(original, renewed, claims))
                throw new InvalidIdentityPrincipalException("Cannot renew a missing principal or one with conflicting account evidence.");
        };
    }

    internal static (string? Login, string? Logout) GetApplicationCookiePaths(IServiceProvider services)
    {
        // Named options alone can return framework defaults even if the host has no application cookie.
        var schemes = services.GetRequiredService<IOptions<AuthenticationOptions>>().Value.SchemeMap;
        if (!schemes.TryGetValue(IdentityConstants.ApplicationScheme, out var scheme) ||
            !typeof(CookieAuthenticationHandler).IsAssignableFrom(scheme.HandlerType))
            return default;

        var cookie = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var inferred = services.GetService<IdentityCookiePaths>();
        return (CookiePath(cookie.LoginPath, inferred?.Login), CookiePath(cookie.LogoutPath, inferred?.Logout));
    }

    private static string? CookiePath(PathString path, PathString? inferred)
    {
        if (!DrnPageOptions.IsValidAppPage(path.Value)) return null;
        return path == inferred ? DrnPageConfigurator.ToBrowserUrl(path) : path.ToUriComponent();
    }

    internal static void ConfigureMfa(WebApplication application, Func<MfaExemptionConfig?> configureMfaExemption)
    {
        var exemptionOptions = application.Services.GetRequiredService<MfaExemptionOptions>();
        var exemptionConfig = configureMfaExemption();
        if (exemptionConfig != null)
        {
            exemptionOptions.MapFromConfig(exemptionConfig);
            application.UseMiddleware<MfaExemptionMiddleware>();
        }

        var pages = application.Services.GetRequiredService<IOptions<DrnPageOptions>>().Value;
        if (pages.MfaRedirection.Enabled)
            application.UseMiddleware<MfaRedirectionMiddleware>();
    }

    internal static void ConfigureAuthorizationOptions(AuthorizationOptions options)
    {
        options.AddPolicy(AuthPolicy.Mfa, policy => policy.AddRequirements(new MfaRequirement()));
        options.AddPolicy(AuthPolicy.MfaExempt, policy => policy.AddRequirements(new MfaExemptRequirement()));

        options.DefaultPolicy = options.GetPolicy(AuthPolicy.Mfa)!;
        options.FallbackPolicy = options.GetPolicy(AuthPolicy.Mfa)!;
    }
}
