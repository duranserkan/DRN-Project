using System.Globalization;
using System.Security.Claims;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace DRN.Framework.Hosting.Identity;

internal sealed class IdentityApplicationCookieEvents : CookieAuthenticationEvents
{
    private const string SessionStart = ".drn.session-start";
    private const string StrictCookie = ".drn.same-site-strict";
    private static readonly Func<CookieSlidingExpirationContext, Task> DefaultSlidingCheck =
        new CookieAuthenticationEvents().OnCheckSlidingExpiration;
    private Func<bool>? _usesDefaultSlidingCheck;

    internal static bool RequiresStrictCookie(AuthenticationProperties properties) => properties.Items.ContainsKey(StrictCookie);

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
        if (eventsType == null && events.GetType() == typeof(CookieAuthenticationEvents))
        {
            // A later configurator can replace either delegate. Only skip a known no-op.
            var forward = wrapped.OnCheckSlidingExpiration;
            wrapped._usesDefaultSlidingCheck = () =>
                wrapped.OnCheckSlidingExpiration == forward && events.OnCheckSlidingExpiration == DefaultSlidingCheck;
        }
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
        var strict = RequiresStrictCookie(context.Properties);
        var issued = context.Properties.IssuedUtc;
        var originalExpiry = context.Properties.ExpiresUtc;
        await base.SigningIn(context);

        // A host may shorten a session. Reapply the original bounds after it finishes editing the ticket.
        context.Properties.Items[SessionStart] = originalStart;
        var tightened = context.Options.Cookie.SameSite == SameSiteMode.Lax && context.CookieOptions.SameSite == SameSiteMode.Strict;
        if (restricted || MfaPrincipal.IsRestricted(context.Principal))
        {
            context.CookieOptions.SameSite = SameSiteMode.Strict;
            if (deadline - start > IdentityMfaPolicy.PartialMfaLifetime)
                deadline = start.Add(IdentityMfaPolicy.PartialMfaLifetime);
            if (originalExpiry is { } expiry && expiry < deadline) deadline = expiry;
            context.Properties.IssuedUtc = issued;
            context.Properties.AllowRefresh = false;
            context.Properties.IsPersistent = false;
            context.CookieOptions.Expires = null;
            context.CookieOptions.MaxAge = null;
        }
        else if (strict || tightened)
        {
            // Renewals rebuild cookie options. Carry the host's tighter choice in the protected ticket.
            context.Properties.Items[StrictCookie] = "1";
            context.CookieOptions.SameSite = SameSiteMode.Strict;
        }
        ApplySignInDeadline(context, deadline, clock);
    }

    private static void ApplySignInDeadline(CookieSigningInContext context, DateTimeOffset deadline, TimeProvider clock)
    {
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
        // ValidatePrincipal checks the deadline before accepting any ticket, even when no slide is due.
        if (!context.ShouldRenew && _usesDefaultSlidingCheck?.Invoke() == true) return;

        if (SessionExpired(context.Properties, context.Options))
        {
            context.ShouldRenew = false;
            return;
        }

        var cookie = Capture?.Invoke(context);
        var originalStart = EnforceFixedMfaDeadline ? context.Properties.Items[SessionStart] : null;
        var strict = RequiresStrictCookie(context.Properties);
        // A callback can request renewal and edit the same ticket. Only Items persist across requests.
        var issuedItems = cookie == null ? null : new Dictionary<string, string?>(context.Properties.Items, StringComparer.Ordinal);
        if (cookie != null) context.HttpContext.Features.Set(cookie);
        try
        {
            await base.CheckSlidingExpiration(context);
            RestoreTicketRestrictions(context.Properties, originalStart, strict);
        }
        catch
        {
            if (cookie != null) context.HttpContext.Features.Set<IssuedCookie>(null);
            throw;
        }
        // The handler checks sliding expiry before validation. Only schedule the write after acceptance.
        if (context.ShouldRenew && cookie != null)
        {
            cookie.SlidingRenewal = new AuthenticationTicket(cookie.Original, new AuthenticationProperties(issuedItems!), context.Scheme.Name);
            context.ShouldRenew = false;
        }
    }

    private static void RestoreTicketRestrictions(AuthenticationProperties properties, string? originalStart, bool strict)
    {
        if (originalStart != null) properties.Items[SessionStart] = originalStart;
        if (strict) properties.Items[StrictCookie] = "1";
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
            var strict = RequiresStrictCookie(context.Properties);
            var expires = context.Properties.ExpiresUtc;
            var issued = context.Properties.IssuedUtc;
            await base.ValidatePrincipal(context);
            RestoreTicketRestrictions(context.Properties, originalStart, strict);
            if (claims != null && context.Principal is { } validated && !PreservesPendingMfa(validated, pending, subject, claims))
                context.RejectPrincipal();
            if (restricted || MfaPrincipal.IsRestricted(context.Principal))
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

    private static bool PreservesPendingMfa(ClaimsPrincipal validated, MfaPrincipal.PendingMfaState pending, Claim? subject,
        AuthenticationClaimConfig claims) =>
        pending is not { Setup: true, Challenge: true } && pending == MfaPrincipal.PendingState(validated) &&
        SubjectClaims.SameAccount(subject, IdentityMfaPolicy.AccountSubject(validated, claims));

    private static async Task ValidateEmailAndRenewAsync(CookieValidatePrincipalContext context, IssuedCookie cookie, ClaimsPrincipal principal)
    {
        var http = context.HttpContext;
        if (!await cookie.ValidateAsync(http, principal))
        {
            context.RejectPrincipal();
            context.ShouldRenew = false;
            if (!http.Response.HasStarted && !cookie.ExplicitWrite)
                await CookieHandlerAccess.SignOutLocallyAsync(http, context.Scheme.Name);
            return;
        }

        if (http.Response.HasStarted)
        {
            context.ShouldRenew = false;
            return;
        }

        // Explicit renewal uses the validated ticket. Automatic renewal must exclude request-only edits.
        if (!context.ShouldRenew && !cookie.ExplicitWrite && context.Properties.AllowRefresh != false && cookie.SlidingRenewal is { } ticket)
            await CookieHandlerAccess.RequestRefreshAsync(http, context.Scheme.Name, ticket);
    }

    internal static Task SignOutApplicationLocallyAsync(HttpContext http) =>
        CookieHandlerAccess.SignOutLocallyAsync(http, IdentityConstants.ApplicationScheme);
}
