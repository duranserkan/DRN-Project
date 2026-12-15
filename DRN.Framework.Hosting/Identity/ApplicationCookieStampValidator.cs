using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Encodings.Web;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal sealed class IdentityApplicationCookieHandler(IOptionsMonitor<CookieAuthenticationOptions> options,
    ILoggerFactory logger, UrlEncoder encoder) : CookieAuthenticationHandler(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var result = await base.HandleAuthenticateAsync();
        // Sliding and stamp refresh bypass SigningIn. FinishResponseAsync uses this expiry for both store and browser.
        if (Events is IdentityApplicationCookieEvents { EnforceFixedMfaDeadline: true } events &&
            result.Properties is { } properties && RefreshExpiry(this) is { } expiry)
        {
            var deadline = events.SessionDeadline(IdentityApplicationCookieEvents.RecordSessionStart(properties, TimeProvider));
            if (expiry > deadline) RefreshExpiry(this) = deadline;
        }
        return result;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_refreshExpiresUtc")]
    private static extern ref DateTimeOffset? RefreshExpiry(CookieAuthenticationHandler handler);

    protected override async Task FinishResponseAsync()
    {
        if (Options.CookieManager is not RenewalCookieManager || RefreshExpiry(this) == null)
        {
            await base.FinishResponseAsync();
            return;
        }

        Context.Features.Set(this);
        try { await base.FinishResponseAsync(); }
        finally { Context.Features.Set<IdentityApplicationCookieHandler>(null); }
    }

    internal static void LimitRenewalCookies(CookieAuthenticationOptions options)
    {
        if (options.CookieManager is not RenewalCookieManager)
            options.CookieManager = new RenewalCookieManager(options.CookieManager ?? new ChunkingCookieManager());
    }

    private sealed class RenewalCookieManager(ICookieManager inner) : ICookieManager
    {
        public string? GetRequestCookie(HttpContext context, string key) => inner.GetRequestCookie(context, key);
        public void DeleteCookie(HttpContext context, string key, CookieOptions options) => inner.DeleteCookie(context, key, options);

        public void AppendResponseCookie(HttpContext context, string key, string? value, CookieOptions options)
        {
            // The handler rebuilds these per-write options from the scheme after ticket validation.
            if (options.MaxAge is { } age && context.Features.Get<IdentityApplicationCookieHandler>() is { } handler &&
                RefreshExpiry(handler) is { } expiry && age > expiry - handler.TimeProvider.GetUtcNow())
                options.MaxAge = null;
            inner.AppendResponseCookie(context, key, value, options);
        }
    }

    // Identity signs out immediately after rejecting a stale stamp. Only explicit sign-outs may be forwarded.
    public override Task SignOutAsync(AuthenticationProperties? properties) =>
        Context.Features.Get<CookieValidatePrincipalContext>() is { Principal: null } validation &&
        validation.Scheme.Name == Scheme.Name
            ? HandleSignOutAsync(properties ?? new AuthenticationProperties())
            : base.SignOutAsync(properties);
}

internal sealed class ApplicationCookieStampValidator(
    [FromKeyedServices(typeof(ApplicationCookieStampValidator))] ISecurityStampValidator inner) : ISecurityStampValidator
{
    internal static void Register(IServiceCollection services)
    {
        var service = services.LastOrDefault(d => d.ServiceType == typeof(ISecurityStampValidator) && !d.IsKeyedService);
        if (service == null || service.ImplementationType == typeof(ApplicationCookieStampValidator))
            return;

        services.PostConfigure<AuthenticationOptions>(options =>
        {
            if (options.SchemeMap.TryGetValue(IdentityConstants.ApplicationScheme, out var scheme) &&
                scheme.HandlerType == typeof(CookieAuthenticationHandler))
                scheme.HandlerType = typeof(IdentityApplicationCookieHandler);
        });

        // Keep the host validator's lifetime and disposal under the container's control.
        var key = typeof(ApplicationCookieStampValidator);
        services[services.IndexOf(service)] = service switch
        {
            { ImplementationType: { } type } => new ServiceDescriptor(service.ServiceType, key, type, service.Lifetime),
            { ImplementationFactory: { } factory } => new ServiceDescriptor(service.ServiceType, key, (provider, _) => factory(provider), service.Lifetime),
            _ => new ServiceDescriptor(service.ServiceType, key, service.ImplementationInstance!)
        };
        services.Add(ServiceDescriptor.Describe(service.ServiceType, typeof(ApplicationCookieStampValidator), service.Lifetime));
    }

    public async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var features = context.HttpContext.Features;
        if (features.Get<ValidatedCookie>()?.Matches(context) == true) return;

        var issued = context.Principal;
        var pending = context.Options.Events is IdentityApplicationCookieEvents { EnforceFixedMfaDeadline: true } &&
                      issued != null && MfaPrincipal.IsRestricted(issued)
            ? MfaClaimPreservation.CopyPrincipal(issued)
            : null;
        var previous = features.Get<CookieValidatePrincipalContext>();
        features.Set(context);
        try
        {
            await inner.ValidateAsync(context);
            // Identity can rebuild the principal without an OnRefreshingPrincipal hook.
            // Restore evidence only on a successful stamp renewal, before host callbacks run.
            if (pending != null && context.ShouldRenew && context.Principal is { } renewed &&
                !ReferenceEquals(issued, renewed) && !MfaPrincipal.IsRestricted(renewed) &&
                !MfaClaimPreservation.Preserve(pending, renewed, context.HttpContext.RequestServices.GetRequiredService<AuthenticationClaimConfig>()))
                context.RejectPrincipal();
        }
        catch (InvalidIdentityPrincipalException)
        {
            context.RejectPrincipal();
            context.ShouldRenew = false;
            if (!context.HttpContext.Response.HasStarted && context.Scheme.Name == IdentityConstants.ApplicationScheme)
                await context.HttpContext.SignOutAsync(context.Scheme.Name);
        }
        finally
        {
            features.Set(previous);
        }
    }

    internal static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context, CookieAuthenticationEvents host)
    {
        if (host.GetType() == typeof(CookieAuthenticationEvents) && host.OnValidatePrincipal == SecurityStampValidator.ValidatePrincipalAsync)
        {
            await host.ValidatePrincipal(context);
            return;
        }

        await SecurityStampValidator.ValidatePrincipalAsync(context);
        if (context.Principal == null) return;

        // A callback may chain Identity's original delegate or call the validator itself.
        var features = context.HttpContext.Features;
        var previous = features.Get<ValidatedCookie>();
        features.Set(new ValidatedCookie(context, context.Principal));
        try
        {
            await host.ValidatePrincipal(context);
        }
        finally
        {
            features.Set(previous);
        }
    }

    private sealed class ValidatedCookie(CookieValidatePrincipalContext context, ClaimsPrincipal principal)
    {
        internal bool Matches(CookieValidatePrincipalContext other) =>
            ReferenceEquals(context, other) && ReferenceEquals(principal, other.Principal);
    }
}
