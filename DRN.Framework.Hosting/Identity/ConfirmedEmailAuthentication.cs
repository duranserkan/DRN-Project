using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Encodings.Web;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Checks a host's application cookies and bearer credentials, including the original principal during refresh.</summary>
public interface IConfirmedEmailTicketValidator<TUser> where TUser : class
{
    Task<bool> IsCurrentAsync(TUser user, ClaimsPrincipal principal);
}

internal sealed class IdentitySessionValidator<TUser>(SignInManager<TUser> signIn) : IConfirmedEmailTicketValidator<TUser> where TUser : class
{
    public async Task<bool> IsCurrentAsync(TUser user, ClaimsPrincipal principal)
    {
        var users = signIn.UserManager;
        if (users.SupportsUserLockout && await users.IsLockedOutAsync(user)) return false;
        if (!users.SupportsUserSecurityStamp) return true;
        var stamp = principal.FindFirstValue(users.Options.ClaimsIdentity.SecurityStampClaimType);
        return !string.IsNullOrEmpty(stamp) && await signIn.ValidateSecurityStampAsync(user, stamp);
    }
}

public static class ConfirmedEmailAuthentication
{
    /// <summary>Require confirmed email for sign-in and previously issued Identity credentials.</summary>
    public static IServiceCollection AddConfirmedEmailAuthentication<TUser>(this IServiceCollection services) where TUser : class
    {
        ApplicationCookieStampValidator.Register(services);
        services.AddOptions<IdentityOptions>()
            .Configure(options => options.SignIn.RequireConfirmedEmail = true)
            .Validate(options => options.SignIn.RequireConfirmedEmail, "A confirmed email is required for authentication.")
            .ValidateOnStart();
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
            .PostConfigure(options => IdentityApplicationCookieEvents.Wrap(options).Capture = IssuedCookie<TUser>.Capture)
            .Validate(options => options.EventsType == null && options.Events is IdentityApplicationCookieEvents events &&
                                 events.Capture == IssuedCookie<TUser>.Capture,
                "Confirmed email authentication requires its application cookie events. Set host events with ConfigureApplicationCookie.")
            .Validate(options => options.ForwardAuthenticate == null &&
                                 options.ForwardDefault == null &&
                                 options.ForwardDefaultSelector == null,
                "Confirmed email authentication does not allow ForwardAuthenticate, ForwardDefault, or ForwardDefaultSelector on Identity.Application.")
            .ValidateOnStart();
        return services.PostConfigure<AuthenticationOptions>(options =>
            WrapIdentityScheme<TUser>(options, IdentityConstants.BearerScheme));
    }

    internal static Task<bool> IsTicketCurrentAsync<TUser>(IServiceProvider services, TUser user, ClaimsPrincipal principal) where TUser : class =>
        IsTicketCurrentAsync(services.GetServices<IConfirmedEmailTicketValidator<TUser>>(), user, principal);

    // Both refresh paths have already validated the stamp and checked lockout through Identity.
    internal static Task<bool> ValidateHostTicketsAsync<TUser>(IServiceProvider services, TUser user, ClaimsPrincipal principal) where TUser : class =>
        IsTicketCurrentAsync(services.GetServices<IConfirmedEmailTicketValidator<TUser>>()
            .Where(validator => validator is not IdentitySessionValidator<TUser>), user, principal);

    internal static async Task<bool> IsTicketCurrentAsync<TUser>(IEnumerable<IConfirmedEmailTicketValidator<TUser>> validators,
        TUser user, ClaimsPrincipal principal) where TUser : class
    {
        foreach (var validator in validators)
            if (!await validator.IsCurrentAsync(user, principal)) return false;
        return true;
    }

    private static void WrapIdentityScheme<TUser>(AuthenticationOptions options, string name) where TUser : class
    {
        if (!options.SchemeMap.TryGetValue(name, out var scheme) || scheme.HandlerType is not { } handlerType)
            return;

        // Identity's bearer handler is internal and lacks an OnTokenValidated event. Retain the host's registered handler and its named options.
        if (!handlerType.IsGenericType || handlerType.GetGenericTypeDefinition() != typeof(ConfirmedEmailHandler<,>))
            scheme.HandlerType = typeof(ConfirmedEmailHandler<,>).MakeGenericType(typeof(TUser), handlerType);
    }
}

internal sealed class IdentityApplicationCookieHandler(IOptionsMonitor<CookieAuthenticationOptions> options,
    ILoggerFactory logger, UrlEncoder encoder) : CookieAuthenticationHandler(options, logger, encoder)
{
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

internal sealed class IdentityApplicationCookieEvents : CookieAuthenticationEvents
{
    private const string SessionStart = ".drn.session-start";

    internal Func<PrincipalContext<CookieAuthenticationOptions>, IssuedCookie>? Capture { get; set; }
    internal bool EnforceFixedMfaDeadline { get; set; }

    internal static IdentityApplicationCookieEvents Wrap(CookieAuthenticationOptions options)
    {
        var existingEvents = options.Events as IdentityApplicationCookieEvents;
        if (existingEvents != null && options.EventsType == null)
            return existingEvents;

        var events = options.Events ?? new CookieAuthenticationEvents();
        var eventsType = options.EventsType;
        var eventsKey = new object();
        CookieAuthenticationEvents HostEvents(HttpContext http)
        {
            if (eventsType == null) return events;
            if (http.Items.TryGetValue(eventsKey, out var existing)) return (CookieAuthenticationEvents)existing!;
            var resolved = (CookieAuthenticationEvents)http.RequestServices.GetRequiredService(eventsType);
            http.Items[eventsKey] = resolved;
            return resolved;
        }

        options.EventsType = null;
        var wrapped = new IdentityApplicationCookieEvents
        {
            Capture = existingEvents?.Capture,
            EnforceFixedMfaDeadline = existingEvents?.EnforceFixedMfaDeadline == true,
            OnCheckSlidingExpiration = context => HostEvents(context.HttpContext).CheckSlidingExpiration(context),
            OnSigningIn = context => HostEvents(context.HttpContext).SigningIn(context),
            OnSignedIn = context => HostEvents(context.HttpContext).SignedIn(context),
            OnSigningOut = context => HostEvents(context.HttpContext).SigningOut(context),
            OnRedirectToLogin = context => HostEvents(context.HttpContext).RedirectToLogin(context),
            OnRedirectToLogout = context => HostEvents(context.HttpContext).RedirectToLogout(context),
            OnRedirectToAccessDenied = context => HostEvents(context.HttpContext).RedirectToAccessDenied(context),
            OnRedirectToReturnUrl = context => HostEvents(context.HttpContext).RedirectToReturnUrl(context),
            OnValidatePrincipal = context => ApplicationCookieStampValidator.ValidatePrincipalAsync(context, HostEvents(context.HttpContext))
        };
        options.Events = wrapped;
        return wrapped;
    }

    internal static void RecordSessionStart(AuthenticationProperties properties, TimeProvider clock)
    {
        var start = properties.IssuedUtc ?? clock.GetUtcNow();
        properties.Items.TryAdd(SessionStart, start.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
    }

    private bool SessionExpired(AuthenticationProperties properties, CookieAuthenticationOptions options) =>
        EnforceFixedMfaDeadline && (!properties.Items.TryGetValue(SessionStart, out var start) ||
            !long.TryParse(start, CultureInfo.InvariantCulture, out var seconds) ||
            seconds <= (options.TimeProvider ?? TimeProvider.System).GetUtcNow().AddHours(-24).ToUnixTimeSeconds());

    public override Task SigningIn(CookieSigningInContext context)
    {
        if (EnforceFixedMfaDeadline)
            RecordSessionStart(context.Properties, context.Options.TimeProvider ?? TimeProvider.System);
        if (context.HttpContext.Features.Get<IssuedCookie>() is { } cookie) cookie.ExplicitWrite = true;
        return base.SigningIn(context);
    }

    public override Task SigningOut(CookieSigningOutContext context)
    {
        if (context.HttpContext.Features.Get<IssuedCookie>() is { } cookie) cookie.ExplicitWrite = true;
        return base.SigningOut(context);
    }

    public override async Task CheckSlidingExpiration(CookieSlidingExpirationContext context)
    {
        if (SessionExpired(context.Properties, context.Options))
        {
            context.ShouldRenew = false;
            return;
        }
        if (Capture == null)
        {
            await base.CheckSlidingExpiration(context);
            return;
        }
        var cookie = Capture(context);
        var issuedProperties = context.Properties.Clone();
        context.HttpContext.Features.Set(cookie);
        try
        {
            await base.CheckSlidingExpiration(context);
        }
        catch
        {
            context.HttpContext.Features.Set<IssuedCookie>(null);
            throw;
        }
        // The handler checks sliding expiry before validation. Only schedule the write after acceptance.
        if (context.ShouldRenew)
        {
            cookie.SlidingRenewal = new AuthenticationTicket(cookie.Original, issuedProperties, context.Scheme.Name);
            context.ShouldRenew = false;
        }
    }

    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var http = context.HttpContext;
        try
        {
            if (context.Principal == null || SessionExpired(context.Properties, context.Options))
            {
                context.RejectPrincipal();
                context.ShouldRenew = false;
                return;
            }
            var cookie = http.Features.Get<IssuedCookie>() ?? Capture?.Invoke(context);
            if (cookie != null) http.Features.Set(cookie);
            var pending = EnforceFixedMfaDeadline ? MfaPrincipal.PendingState(context.Principal) : default;
            var restricted = pending.Setup || pending.Challenge;
            var claims = restricted ? http.RequestServices.GetRequiredService<AuthenticationClaimConfig>() : null;
            var subject = claims == null ? null : IdentityMfaPolicy.AccountSubject(context.Principal, claims);
            var fixedDeadline = restricted && context.Properties.AllowRefresh == false;
            var expires = context.Properties.ExpiresUtc;
            var issued = context.Properties.IssuedUtc;
            await base.ValidatePrincipal(context);
            if (claims != null && context.Principal is { } validated &&
                (pending is (true, true) || pending != MfaPrincipal.PendingState(validated) ||
                 !SubjectClaims.SameAccount(subject, IdentityMfaPolicy.AccountSubject(validated, claims))))
                context.RejectPrincipal();
            if (fixedDeadline)
            {
                context.Properties.AllowRefresh = false;
                context.Properties.IssuedUtc = issued;
                context.Properties.ExpiresUtc = expires;
                context.ShouldRenew = false;
            }

            if (context.Principal is not { } principal)
                context.ShouldRenew = false;
            else if (cookie != null)
                await ValidateEmailAndRenewAsync(context, cookie, principal);
        }
        finally
        {
            http.Features.Set<IssuedCookie>(null);
        }
    }

    private static async Task ValidateEmailAndRenewAsync(CookieValidatePrincipalContext context, IssuedCookie cookie, ClaimsPrincipal principal)
    {
        var http = context.HttpContext;
        if (!await cookie.ValidateAsync(http, principal))
        {
            context.RejectPrincipal();
            context.ShouldRenew = false;
            if (!http.Response.HasStarted && !cookie.ExplicitWrite)
                await SignOutLocallyAsync(await GetCookieHandlerAsync(http, context.Scheme.Name), null);
            return;
        }

        if (http.Response.HasStarted)
        {
            context.ShouldRenew = false;
            return;
        }

        // Explicit renewal uses the validated ticket. Automatic renewal must exclude request-only edits.
        if (!context.ShouldRenew && !cookie.ExplicitWrite && context.Properties.AllowRefresh != false && cookie.SlidingRenewal is { } ticket)
            RequestRefresh(await GetCookieHandlerAsync(http, context.Scheme.Name), ticket, null);
    }

    internal static async Task SignOutApplicationLocallyAsync(HttpContext http) =>
        await SignOutLocallyAsync(await GetCookieHandlerAsync(http, IdentityConstants.ApplicationScheme), null);

    private static async Task<CookieAuthenticationHandler> GetCookieHandlerAsync(HttpContext http, string scheme)
    {
        var handlers = http.RequestServices.GetRequiredService<IAuthenticationHandlerProvider>();
        return await handlers.GetHandlerAsync(http, scheme) as CookieAuthenticationHandler
            ?? throw new InvalidOperationException("Identity requires an application cookie handler.");
    }

    // Keep ticket protection, session state, write suppression and cache headers on the request's own handler.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RequestRefresh")]
    private static extern void RequestRefresh(CookieAuthenticationHandler handler, AuthenticationTicket ticket, ClaimsPrincipal? replacedPrincipal);

    // Rejection and forced revocation target this local ticket even when explicit sign-outs are forwarded.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "HandleSignOutAsync")]
    private static extern Task SignOutLocallyAsync(CookieAuthenticationHandler handler, AuthenticationProperties? properties);
}

internal abstract class IssuedCookie
{
    internal abstract ClaimsPrincipal Original { get; }
    internal AuthenticationTicket? SlidingRenewal { get; set; }
    internal bool ExplicitWrite { get; set; }
    internal abstract Task<bool> ValidateAsync(HttpContext http, ClaimsPrincipal principal);
}

internal sealed class IssuedCookie<TUser> : IssuedCookie where TUser : class
{
    private readonly UserManager<TUser> _users;
    private readonly ClaimsPrincipal _original;
    private readonly string? _issuedUserId;
    private readonly IConfirmedEmailTicketValidator<TUser>[] _validators;
    internal override ClaimsPrincipal Original { get; }

    private IssuedCookie(UserManager<TUser> users, ClaimsPrincipal original, IConfirmedEmailTicketValidator<TUser>[] validators, bool sliding)
    {
        _users = users;
        _original = original;
        _issuedUserId = users.GetUserId(original);
        _validators = validators;
        // Host callbacks can replace the principal or edit its claims in place.
        Original = validators.Length > 0 || sliding ? MfaClaimPreservation.CopyPrincipal(original) : original;
    }

    internal static IssuedCookie Capture(PrincipalContext<CookieAuthenticationOptions> context)
    {
        var services = context.HttpContext.RequestServices;
        var validators = services.GetServices<IConfirmedEmailTicketValidator<TUser>>();
        var users = services.GetRequiredService<UserManager<TUser>>();
        return new IssuedCookie<TUser>(users, context.Principal!, validators as IConfirmedEmailTicketValidator<TUser>[] ?? validators.ToArray(),
            context is CookieSlidingExpirationContext);
    }

    internal override async Task<bool> ValidateAsync(HttpContext http, ClaimsPrincipal principal)
    {
        var user = await _users.GetUserAsync(principal);
        var accepted = user != null && await _users.IsEmailConfirmedAsync(user) && await IsCurrentAsync(user, principal);
        if (!accepted)
            await _users.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "rejected", "cookie_rejected", LogLevel.Warning, http);
        return accepted;
    }

    private async Task<bool> IsCurrentAsync(TUser currentUser, ClaimsPrincipal principal)
    {
        if (_issuedUserId == null) return false;
        var issuedUser = currentUser;
        if (_issuedUserId != _users.GetUserId(principal))
        {
            var originalUser = await _users.FindByIdAsync(_issuedUserId);
            if (originalUser == null || !await _users.IsEmailConfirmedAsync(originalUser)) return false;
            issuedUser = originalUser;
        }

        // Keep the copy for sliding renewal isolated from host validators.
        if (_validators.Length > 0 && HasChanged(principal) &&
            !await ConfirmedEmailAuthentication.IsTicketCurrentAsync(_validators, issuedUser, MfaClaimPreservation.CopyPrincipal(Original)))
            return false;

        return await ConfirmedEmailAuthentication.IsTicketCurrentAsync(_validators, currentUser, principal);
    }

    private bool HasChanged(ClaimsPrincipal principal)
    {
        if (!ReferenceEquals(_original, principal)) return true;
        using var issued = Original.Identities.GetEnumerator();
        foreach (var identity in principal.Identities)
            if (!issued.MoveNext() || !MatchesIdentity(issued.Current, identity)) return true;
        return issued.MoveNext();
    }

    private static bool MatchesIdentity(ClaimsIdentity issued, ClaimsIdentity current)
    {
        if (issued.AuthenticationType != current.AuthenticationType || issued.NameClaimType != current.NameClaimType ||
            issued.RoleClaimType != current.RoleClaimType || !Equals(issued.BootstrapContext, current.BootstrapContext))
            return false;

        using var claims = issued.Claims.GetEnumerator();
        foreach (var claim in current.Claims)
            if (!claims.MoveNext() || !MfaClaimPreservation.MatchesClaim(claims.Current, claim)) return false;

        if (claims.MoveNext()) return false;
        return issued.Actor == null ? current.Actor == null : current.Actor != null && MatchesIdentity(issued.Actor, current.Actor);
    }
}

internal sealed class ConfirmedEmailHandler<TUser, THandler>(IServiceProvider services) : IAuthenticationSignInHandler
    where TUser : class where THandler : class, IAuthenticationSignInHandler
{
    private readonly THandler _handler = ActivatorUtilities.GetServiceOrCreateInstance<THandler>(services);
    private Task<AuthenticateResult>? _authentication;

    public Task InitializeAsync(AuthenticationScheme scheme, HttpContext context)
    {
        _authentication = null;
        return _handler.InitializeAsync(new AuthenticationScheme(scheme.Name, scheme.DisplayName, typeof(THandler)), context);
    }

    public Task<AuthenticateResult> AuthenticateAsync() => _authentication ??= AuthenticateConfirmedUserAsync();

    private async Task<AuthenticateResult> AuthenticateConfirmedUserAsync()
    {
        var result = await _handler.AuthenticateAsync();
        if (!result.Succeeded)
            return result;

        var users = services.GetRequiredService<UserManager<TUser>>();
        var user = await users.GetUserAsync(result.Principal);
        if (user == null || !await users.IsEmailConfirmedAsync(user) ||
            !await ConfirmedEmailAuthentication.IsTicketCurrentAsync(services, user, result.Principal))
        {
            await users.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "rejected", "bearer_rejected", LogLevel.Warning,
                services.GetService<IHttpContextAccessor>()?.HttpContext);
            return AuthenticateResult.Fail("Account confirmation required.");
        }

        return result;
    }

    public Task ChallengeAsync(AuthenticationProperties? properties) => _handler.ChallengeAsync(properties);
    public Task ForbidAsync(AuthenticationProperties? properties) => _handler.ForbidAsync(properties);
    public Task SignInAsync(ClaimsPrincipal user, AuthenticationProperties? properties) => _handler.SignInAsync(user, properties);
    public Task SignOutAsync(AuthenticationProperties? properties) => _handler.SignOutAsync(properties);
}
