using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity;

internal sealed class IdentityApplicationCookieEvents : CookieAuthenticationEvents
{
    private const string SessionStart = ".drn.session-start";

    internal Func<PrincipalContext<CookieAuthenticationOptions>, IssuedCookie>? Capture { get; set; }
    internal bool EnforceFixedMfaDeadline { get; set; }
    internal TimeSpan MaxSessionLifetime { get; set; } = IdentityMfaPolicy.DefaultMaxSessionLifetime;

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
            MaxSessionLifetime = existingEvents?.MaxSessionLifetime ?? IdentityMfaPolicy.DefaultMaxSessionLifetime,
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

    internal static DateTimeOffset RecordSessionStart(AuthenticationProperties properties, TimeProvider clock)
    {
        if (properties.Items.TryGetValue(SessionStart, out var existing) &&
            long.TryParse(existing, CultureInfo.InvariantCulture, out var existingSeconds) &&
            existingSeconds >= DateTimeOffset.MinValue.ToUnixTimeSeconds() &&
            existingSeconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            return DateTimeOffset.FromUnixTimeSeconds(existingSeconds);

        var start = properties.IssuedUtc ?? clock.GetUtcNow();
        var seconds = start.ToUnixTimeSeconds();
        properties.Items[SessionStart] = seconds.ToString(CultureInfo.InvariantCulture);
        return DateTimeOffset.FromUnixTimeSeconds(seconds);
    }

    private bool SessionExpired(AuthenticationProperties properties, CookieAuthenticationOptions options) =>
        EnforceFixedMfaDeadline && (!properties.Items.TryGetValue(SessionStart, out var start) ||
            !long.TryParse(start, CultureInfo.InvariantCulture, out var seconds) ||
            seconds <= (options.TimeProvider ?? TimeProvider.System).GetUtcNow().Subtract(MaxSessionLifetime).ToUnixTimeSeconds());

    internal DateTimeOffset SessionDeadline(DateTimeOffset start) =>
        start <= DateTimeOffset.MaxValue - MaxSessionLifetime ? start.Add(MaxSessionLifetime) : DateTimeOffset.MaxValue;

    public override async Task SigningIn(CookieSigningInContext context)
    {
        if (context.HttpContext.Features.Get<IssuedCookie>() is { } cookie) cookie.ExplicitWrite = true;
        if (!EnforceFixedMfaDeadline)
        {
            await base.SigningIn(context);
            return;
        }

        var clock = context.Options.TimeProvider ?? TimeProvider.System;
        var start = RecordSessionStart(context.Properties, clock);
        var originalStart = context.Properties.Items[SessionStart];
        var deadline = SessionDeadline(start);
        var restricted = MfaPrincipal.IsRestricted(context.Principal);
        var issued = context.Properties.IssuedUtc;
        var originalExpiry = context.Properties.ExpiresUtc;
        await base.SigningIn(context);

        // A host may shorten a session. Reapply the original bounds after it finishes editing the ticket.
        context.Properties.Items[SessionStart] = originalStart;
        if (restricted)
        {
            if (deadline - start > IdentityMfaPolicy.PartialMfaLifetime)
                deadline = start.Add(IdentityMfaPolicy.PartialMfaLifetime);
            if (originalExpiry is { } expiry && expiry < deadline) deadline = expiry;
            context.Properties.IssuedUtc = issued;
            context.Properties.AllowRefresh = false;
            context.Properties.IsPersistent = false;
            context.CookieOptions.Expires = null;
            context.CookieOptions.MaxAge = null;
        }
        if (context.Properties.ExpiresUtc is { } shorter && shorter < deadline) deadline = shorter;
        context.Properties.ExpiresUtc = deadline;
        if (context.CookieOptions.Expires > deadline)
            context.CookieOptions.Expires = deadline;
        // Max-Age takes precedence over Expires in browsers.
        if (context.CookieOptions.MaxAge is { } age && age > deadline - clock.GetUtcNow())
            context.CookieOptions.MaxAge = null;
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
            var originalStart = EnforceFixedMfaDeadline ? context.Properties.Items[SessionStart] : null;
            var expires = context.Properties.ExpiresUtc;
            var issued = context.Properties.IssuedUtc;
            await base.ValidatePrincipal(context);
            if (originalStart != null) context.Properties.Items[SessionStart] = originalStart;
            if (claims != null && context.Principal is { } validated &&
                (pending is { Setup: true, Challenge: true } || pending != MfaPrincipal.PendingState(validated) ||
                 !SubjectClaims.SameAccount(subject, IdentityMfaPolicy.AccountSubject(validated, claims))))
                context.RejectPrincipal();
            if (restricted)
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
            ?? throw ExceptionFor.Configuration("Identity requires an application cookie handler.");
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

    private bool HasChanged(ClaimsPrincipal principal) =>
        !ReferenceEquals(_original, principal) || !MatchesInOrder(Original.Identities, principal.Identities, MatchesIdentity);

    private static bool MatchesInOrder<T>(IEnumerable<T> issued, IEnumerable<T> current, Func<T, T, bool> matches)
    {
        using var original = issued.GetEnumerator();
        using var candidate = current.GetEnumerator();
        while (candidate.MoveNext())
            if (!original.MoveNext() || !matches(original.Current, candidate.Current)) return false;

        return !original.MoveNext();
    }

    private static bool MatchesIdentity(ClaimsIdentity issued, ClaimsIdentity current)
    {
        if (issued.AuthenticationType != current.AuthenticationType || issued.NameClaimType != current.NameClaimType ||
            issued.RoleClaimType != current.RoleClaimType || !Equals(issued.BootstrapContext, current.BootstrapContext))
            return false;

        if (!MatchesInOrder(issued.Claims, current.Claims, MfaClaimPreservation.MatchesClaim)) return false;
        return issued.Actor == null ? current.Actor == null : current.Actor != null && MatchesIdentity(issued.Actor, current.Actor);
    }
}
