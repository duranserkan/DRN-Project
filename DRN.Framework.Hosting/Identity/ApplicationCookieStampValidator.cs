using System.Security.Claims;
using System.Text.Encodings.Web;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.DrnProgram.Configurators;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal sealed class IdentityApplicationCookieHandler(IOptionsMonitor<CookieAuthenticationOptions> options,
    ILoggerFactory logger, UrlEncoder encoder) : CookieAuthenticationHandler(options, logger, encoder)
{
    private bool? _renewStrict;

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var result = await base.HandleAuthenticateAsync();
        // Sliding and stamp refresh bypass SigningIn. FinishResponseAsync uses this expiry for both store and browser.
        if (result.Succeeded && Events is IdentityApplicationCookieEvents { EnforceFixedMfaDeadline: true } events &&
            result.Properties is { } properties && CookieHandlerAccess.TryGetRefreshExpiry(this, out _))
        {
            var deadline = events.SessionDeadline(IdentityApplicationCookieEvents.RecordSessionStart(properties, TimeProvider));
            CookieHandlerAccess.LimitRefreshExpiry(this, deadline);
            _renewStrict = IdentityApplicationCookieEvents.RequiresStrictCookie(properties);
        }
        return result;
    }

    protected override async Task HandleSignInAsync(ClaimsPrincipal user, AuthenticationProperties? properties)
    {
        if (Options.CookieManager is not RenewalCookieManager { AllowLax: true } manager)
        {
            await base.HandleSignInAsync(user, properties);
            return;
        }

        // A replacement handler can share the scheme options without enforcing per-ticket restrictions on renewal.
        var previous = Context.Features.Get<RenewalCookieManager>();
        Context.Features.Set(manager);
        try { await base.HandleSignInAsync(user, properties); }
        finally { Context.Features.Set(previous); }
    }

    protected override async Task FinishResponseAsync()
    {
        // The stock handler can schedule a slide before validation rejects the ticket or throws.
        if (_renewStrict == null && Events is IdentityApplicationCookieEvents { EnforceFixedMfaDeadline: true }) return;
        if (Options.CookieManager is not RenewalCookieManager || !CookieHandlerAccess.TryGetRefreshExpiry(this, out _))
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

    private static readonly object ApplicationWrite = new();

    internal static void EnableApplicationLax(CookieAuthenticationOptions options)
    {
        if (options.CookieManager is RenewalCookieManager manager)
            manager.ConfigureLax(options.Cookie.SameSite);
    }

    internal static void ConfigureApplicationWrite(CookiePolicyOptions policy, IServiceProviderIsService services)
    {
        if (policy.MinimumSameSitePolicy != SameSiteMode.Strict || !services.IsService(typeof(IdentityCookiePaths))) return;
        var hostAppend = policy.OnAppendCookie;
        policy.OnAppendCookie = append =>
        {
            var items = append.Context.Items;
            if (!items.TryGetValue(ApplicationWrite, out var active) || !ReferenceEquals(active, append.CookieOptions))
            {
                hostAppend?.Invoke(append);
                return;
            }

            append.CookieOptions.SameSite = SameSiteMode.Lax;
            if (hostAppend == null) return;

            // Isolate nested host writes. A host tightening the root also tightens the remaining chunks.
            items.Remove(ApplicationWrite);
            hostAppend(append);
            if (append.CookieOptions.SameSite == SameSiteMode.Lax) items[ApplicationWrite] = active;
        };
    }

    private sealed class RenewalCookieManager(ICookieManager inner) : ICookieManager
    {
        // Lower-level MFA registration alone leaves the host's SameSite policy intact.
        internal bool? AllowLax { get; private set; }

        internal void ConfigureLax(SameSiteMode mode) =>
            AllowLax = mode == SameSiteMode.Lax && DrnApplicationCookieConfigurator.IsTicketOnlyManager(inner);

        public string? GetRequestCookie(HttpContext context, string key) => inner.GetRequestCookie(context, key);
        public void DeleteCookie(HttpContext context, string key, CookieOptions options) => inner.DeleteCookie(context, key, options);

        public void AppendResponseCookie(HttpContext context, string key, string? value, CookieOptions options)
        {
            // The handler rebuilds these per-write options from the scheme after ticket validation.
            var handler = context.Features.Get<IdentityApplicationCookieHandler>();
            if (handler != null) ApplyRenewalRestrictions(handler, options);
            if (AllowLax is { } allowed && options.SameSite == SameSiteMode.Lax)
            {
                var activeManager = handler?.Options.CookieManager ?? context.Features.Get<RenewalCookieManager>();
                if (!allowed || !ReferenceEquals(activeManager, this)) options.SameSite = SameSiteMode.Strict;
            }
            if (AllowLax != true || options.SameSite != SameSiteMode.Lax || string.IsNullOrEmpty(value))
            {
                inner.AppendResponseCookie(context, key, value, options);
                return;
            }

            var items = context.Items;
            items.TryGetValue(ApplicationWrite, out var previous);
            items[ApplicationWrite] = options;
            try { inner.AppendResponseCookie(context, key, value, options); }
            finally
            {
                if (previous == null) items.Remove(ApplicationWrite);
                else items[ApplicationWrite] = previous;
            }
        }

        private static void ApplyRenewalRestrictions(IdentityApplicationCookieHandler handler, CookieOptions options)
        {
            if (handler._renewStrict == true) options.SameSite = SameSiteMode.Strict;
            if (options.MaxAge is { } age && CookieHandlerAccess.TryGetRefreshExpiry(handler, out var expiry) &&
                age > expiry - handler.TimeProvider.GetUtcNow())
                options.MaxAge = null;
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
