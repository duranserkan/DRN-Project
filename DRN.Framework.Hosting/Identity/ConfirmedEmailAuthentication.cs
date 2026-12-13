using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Encodings.Web;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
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

internal sealed class IdentitySessionValidator<TUser>(UserManager<TUser> users) : IConfirmedEmailTicketValidator<TUser> where TUser : class
{
    public async Task<bool> IsCurrentAsync(TUser user, ClaimsPrincipal principal)
    {
        if (users.SupportsUserLockout && await users.IsLockedOutAsync(user)) return false;
        if (!users.SupportsUserSecurityStamp) return true;
        var stamp = principal.FindFirstValue(users.Options.ClaimsIdentity.SecurityStampClaimType);
        return !string.IsNullOrEmpty(stamp) && stamp == await users.GetSecurityStampAsync(user);
    }
}

public static class ConfirmedEmailAuthentication
{
    /// <summary>Require confirmed email for sign-in and previously issued Identity credentials.</summary>
    public static IServiceCollection AddConfirmedEmailAuthentication<TUser>(this IServiceCollection services) where TUser : class
    {
        IdentityApplicationCookieEvents.ValidateHandlerContract();
        ApplicationCookieStampValidator.Register(services);
        services.AddOptions<IdentityOptions>()
            .Configure(options => options.SignIn.RequireConfirmedEmail = true)
            .Validate(options => options.SignIn.RequireConfirmedEmail, "A confirmed email is required for authentication.")
            .ValidateOnStart();
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
            .PostConfigure(options => IdentityApplicationCookieEvents.Wrap(options)
                .ConfigureConfirmedEmail(
                    IssuedCookie<TUser>.Capture,
                    IssuedCookie<TUser>.Clear,
                    IssuedCookie<TUser>.GetOriginalForSlidingRenewal,
                    IssuedCookie<TUser>.ValidateAsync))
            .Validate(options => options.EventsType == null && options.Events is IdentityApplicationCookieEvents events &&
                                 events.HasConfirmedEmailValidation(IssuedCookie<TUser>.Capture),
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
            ? new ClaimsPrincipal(issued.Identities.Select(identity => identity.Clone()))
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

    internal static void ValidateHandlerContract()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var handler = typeof(CookieAuthenticationHandler);
        if (handler.GetMethod("RequestRefresh", flags, [typeof(AuthenticationTicket), typeof(ClaimsPrincipal)])?.ReturnType != typeof(void) ||
            handler.GetMethod("HandleSignOutAsync", flags, [typeof(AuthenticationProperties)])?.ReturnType != typeof(Task))
            throw new InvalidOperationException("This ASP.NET Core cookie handler is incompatible with DRN Identity ticket renewal.");
    }

    private static readonly object DeferredSlidingRenewalKey = new();
    private static readonly object ExplicitCookieWriteKey = new();
    private static readonly object SlidingCheckRanKey = new();

    internal Action<PrincipalContext<CookieAuthenticationOptions>>? CaptureIssuedPrincipal { get; private set; }
    internal Action<HttpContext>? ClearIssuedPrincipal { get; private set; }
    internal Func<CookieValidatePrincipalContext, ClaimsPrincipal?>? GetOriginalPrincipalForSlidingRenewal { get; private set; }
    internal Func<CookieValidatePrincipalContext, Task<bool>>? ValidateConfirmedEmailAsync { get; private set; }
    internal bool EnforceFixedMfaDeadline { get; set; }

    internal void ConfigureConfirmedEmail(
        Action<PrincipalContext<CookieAuthenticationOptions>> capture,
        Action<HttpContext> clear,
        Func<CookieValidatePrincipalContext, ClaimsPrincipal?> getOriginalForSlidingRenewal,
        Func<CookieValidatePrincipalContext, Task<bool>> validate)
    {
        CaptureIssuedPrincipal = capture;
        ClearIssuedPrincipal = clear;
        GetOriginalPrincipalForSlidingRenewal = getOriginalForSlidingRenewal;
        ValidateConfirmedEmailAsync = validate;
    }

    internal bool HasConfirmedEmailValidation(Action<PrincipalContext<CookieAuthenticationOptions>> capture) =>
        CaptureIssuedPrincipal == capture &&
        ClearIssuedPrincipal != null &&
        GetOriginalPrincipalForSlidingRenewal != null &&
        ValidateConfirmedEmailAsync != null;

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
            CaptureIssuedPrincipal = existingEvents?.CaptureIssuedPrincipal,
            ClearIssuedPrincipal = existingEvents?.ClearIssuedPrincipal,
            GetOriginalPrincipalForSlidingRenewal = existingEvents?.GetOriginalPrincipalForSlidingRenewal,
            ValidateConfirmedEmailAsync = existingEvents?.ValidateConfirmedEmailAsync,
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
        if (ValidateConfirmedEmailAsync != null)
            context.HttpContext.Items[ExplicitCookieWriteKey] = true;
        return base.SigningIn(context);
    }

    public override Task SigningOut(CookieSigningOutContext context)
    {
        if (ValidateConfirmedEmailAsync != null)
            context.HttpContext.Items[ExplicitCookieWriteKey] = true;
        return base.SigningOut(context);
    }

    public override async Task CheckSlidingExpiration(CookieSlidingExpirationContext context)
    {
        var http = context.HttpContext;
        http.Items.Remove(DeferredSlidingRenewalKey);
        http.Items.Remove(ExplicitCookieWriteKey);
        http.Items[SlidingCheckRanKey] = true;
        if (SessionExpired(context.Properties, context.Options))
        {
            context.ShouldRenew = false;
            return;
        }
        CaptureIssuedPrincipal?.Invoke(context);
        var issuedProperties = ValidateConfirmedEmailAsync != null ? context.Properties.Clone() : null;
        await base.CheckSlidingExpiration(context);
        // Defer sliding renewal until ValidatePrincipal succeeds so rejected or failing validations never schedule a premature cookie write.
        if (context.ShouldRenew && issuedProperties != null)
        {
            http.Items[DeferredSlidingRenewalKey] = issuedProperties;
            context.ShouldRenew = false;
        }
    }

    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var http = context.HttpContext;
        if (!http.Items.Remove(SlidingCheckRanKey))
            http.Items.Remove(ExplicitCookieWriteKey);
        CaptureIssuedPrincipal?.Invoke(context);
        var restricted = EnforceFixedMfaDeadline && MfaPrincipal.IsRestricted(context.Principal);
        var claims = restricted ? http.RequestServices.GetRequiredService<AuthenticationClaimConfig>() : null;
        var subject = claims == null ? null : IdentityMfaPolicy.AccountSubject(context.Principal!, claims);
        var pendingState = restricted ? PendingState(context.Principal) : null;
        var fixedDeadline = restricted && context.Properties.AllowRefresh == false;
        var expires = context.Properties.ExpiresUtc;
        var issued = context.Properties.IssuedUtc;
        try
        {
            if (SessionExpired(context.Properties, context.Options))
            {
                context.RejectPrincipal();
                context.ShouldRenew = false;
                return;
            }
            await base.ValidatePrincipal(context);
            if (claims != null && context.Principal is { } validated &&
                (pendingState == null || pendingState != PendingState(validated) ||
                 !IdentityMfaPolicy.SameAccount(subject, IdentityMfaPolicy.AccountSubject(validated, claims))))
                context.RejectPrincipal();
            if (fixedDeadline)
            {
                context.Properties.AllowRefresh = false;
                context.Properties.IssuedUtc = issued;
                context.Properties.ExpiresUtc = expires;
                context.ShouldRenew = false;
            }

            http.Items.Remove(DeferredSlidingRenewalKey, out var deferredProperties);
            await ValidateEmailAndRenewAsync(context, fixedDeadline, deferredProperties as AuthenticationProperties);
        }
        finally
        {
            http.Items.Remove(DeferredSlidingRenewalKey);
            http.Items.Remove(ExplicitCookieWriteKey);
            http.Items.Remove(SlidingCheckRanKey);
            ClearIssuedPrincipal?.Invoke(http);
        }
    }

    private async Task ValidateEmailAndRenewAsync(CookieValidatePrincipalContext context, bool fixedDeadline,
        AuthenticationProperties? issuedProperties)
    {
        if (context.Principal == null)
        {
            context.ShouldRenew = false;
            return;
        }

        if (ValidateConfirmedEmailAsync == null)
            return;

        var http = context.HttpContext;
        var isConfirmed = await ValidateConfirmedEmailAsync(context);
        var hasExplicitWrite = http.Items.Remove(ExplicitCookieWriteKey);

        if (!isConfirmed)
        {
            context.RejectPrincipal();
            context.ShouldRenew = false;
            if (!http.Response.HasStarted && !hasExplicitWrite)
                await SignOutLocallyAsync(await GetCookieHandlerAsync(http, context.Scheme.Name), null);
            return;
        }

        if (http.Response.HasStarted)
        {
            context.ShouldRenew = false;
            return;
        }

        // Explicit renewal uses the validated ticket. Automatic renewal must exclude request-only edits.
        if (!context.ShouldRenew && !fixedDeadline && !hasExplicitWrite && context.Properties.AllowRefresh != false && issuedProperties != null)
        {
            var principal = GetOriginalPrincipalForSlidingRenewal?.Invoke(context) ?? context.Principal;
            var ticket = new AuthenticationTicket(principal, issuedProperties, context.Scheme.Name);
            RequestRefresh(await GetCookieHandlerAsync(http, context.Scheme.Name), ticket, null);
        }
    }

    private static string? PendingState(ClaimsPrincipal? principal)
    {
        var setup = MfaPrincipal.HasState(principal, MfaClaimValues.MfaSetupRequired);
        var challenge = MfaPrincipal.HasState(principal, MfaClaimValues.MfaInProgress);
        if (setup == challenge) return null;
        return setup ? MfaClaimValues.MfaSetupRequired : MfaClaimValues.MfaInProgress;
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

internal sealed class IssuedCookie<TUser> where TUser : class
{
    private readonly record struct ClaimSnapshot(string Type, string Value, string ValueType, string Issuer, string OriginalIssuer,
        KeyValuePair<string, string>[]? Properties);
    private sealed record IdentitySnapshot(
        [property: Sensitive(false, Justification = "ClaimsIdentity authentication scheme name, not credential material.")] string? AuthenticationType,
        string NameClaimType, string RoleClaimType, [property: Sensitive] string? BootstrapContext,
        [property: Sensitive] ClaimSnapshot[] Claims, IdentitySnapshot? Actor);

    private readonly ClaimsPrincipal _original;
    private readonly string? _issuedUserId;
    private readonly IConfirmedEmailTicketValidator<TUser>[] _validators;
    private readonly IdentitySnapshot[]? _issuedIdentities;

    private IssuedCookie(ClaimsPrincipal original, string? issuedUserId, IConfirmedEmailTicketValidator<TUser>[] validators, bool snapshotOriginal)
    {
        _original = original;
        _issuedUserId = issuedUserId;
        _validators = validators;
        // Host events can replace identities or edit claims in place. Snapshot claims without binary ticket serialization.
        _issuedIdentities = validators.Length > 0 || snapshotOriginal ? SnapshotIdentities(original) : null;
    }

    internal static void Capture(PrincipalContext<CookieAuthenticationOptions> context)
    {
        var http = context.HttpContext;
        if (context.Principal is not { } principal || http.Features.Get<IssuedCookie<TUser>>() != null) return;
        var validators = http.RequestServices.GetServices<IConfirmedEmailTicketValidator<TUser>>().ToArray();
        var users = http.RequestServices.GetRequiredService<UserManager<TUser>>();
        http.Features.Set(new IssuedCookie<TUser>(principal, users.GetUserId(principal), validators, context.Options.SlidingExpiration));
    }

    internal static void Clear(HttpContext http) => http.Features.Set<IssuedCookie<TUser>>(null);

    internal static ClaimsPrincipal? GetOriginalForSlidingRenewal(CookieValidatePrincipalContext context)
    {
        var cookie = context.HttpContext.Features.Get<IssuedCookie<TUser>>();
        if (cookie == null || context.Principal == null)
            return null;

        if (ReferenceEquals(cookie._original, context.Principal) &&
            (cookie._issuedIdentities == null || MatchesSnapshot(cookie._issuedIdentities, context.Principal)))
            return null;

        return cookie._issuedIdentities != null
            ? MaterializeSnapshot(cookie._issuedIdentities)
            : cookie._original;
    }

    internal static async Task<bool> ValidateAsync(CookieValidatePrincipalContext context)
    {
        if (context.Principal is not { } principal)
            return false;

        var services = context.HttpContext.RequestServices;
        var users = services.GetRequiredService<UserManager<TUser>>();
        var user = await users.GetUserAsync(principal);
        var cookie = context.HttpContext.Features.Get<IssuedCookie<TUser>>();
        var accepted = user != null && await users.IsEmailConfirmedAsync(user) && (cookie != null
            ? await cookie.IsCurrentAsync(users, user, principal)
            : await ConfirmedEmailAuthentication.IsTicketCurrentAsync(services, user, principal));
        if (!accepted)
            await users.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "rejected", "cookie_rejected", LogLevel.Warning, context.HttpContext);
        return accepted;
    }

    internal async Task<bool> IsCurrentAsync(UserManager<TUser> users, TUser currentUser, ClaimsPrincipal principal)
    {
        if (_issuedUserId == null) return false;
        var issuedUser = currentUser;
        if (!string.Equals(_issuedUserId, users.GetUserId(principal), StringComparison.Ordinal))
        {
            var originalUser = await users.FindByIdAsync(_issuedUserId);
            if (originalUser == null || !await users.IsEmailConfirmedAsync(originalUser)) return false;
            issuedUser = originalUser;
        }

        if (_validators.Length > 0 && _issuedIdentities != null &&
            (!ReferenceEquals(_original, principal) || !MatchesSnapshot(_issuedIdentities, principal)))
        {
            var issuedPrincipal = MaterializeSnapshot(_issuedIdentities);
            if (!await ConfirmedEmailAuthentication.IsTicketCurrentAsync(_validators, issuedUser, issuedPrincipal))
                return false;
        }

        return await ConfirmedEmailAuthentication.IsTicketCurrentAsync(_validators, currentUser, principal);
    }

    private static IdentitySnapshot[] SnapshotIdentities(ClaimsPrincipal principal) =>
        principal.Identities.Select(identity => SnapshotIdentity(identity, null)).ToArray();

    private static IdentitySnapshot SnapshotIdentity(ClaimsIdentity identity, HashSet<ClaimsIdentity>? visited)
    {
        IdentitySnapshot? actorSnapshot = null;
        if (identity.Actor is { } actor)
        {
            visited ??= [with(ReferenceEqualityComparer.Instance)];
            visited.Add(identity);
            if (!visited.Contains(actor))
                actorSnapshot = SnapshotIdentity(actor, visited);
        }

        return new IdentitySnapshot(
            identity.AuthenticationType,
            identity.NameClaimType,
            identity.RoleClaimType,
            identity.BootstrapContext as string,
            identity.Claims.Select(claim => new ClaimSnapshot(
                claim.Type, claim.Value, claim.ValueType, claim.Issuer, claim.OriginalIssuer,
                claim.Properties.Count == 0 ? null : claim.Properties.ToArray())).ToArray(),
            actorSnapshot);
    }

    private static bool MatchesSnapshot(IdentitySnapshot[] snapshots, ClaimsPrincipal principal)
    {
        var index = 0;
        foreach (var identity in principal.Identities)
        {
            if (index >= snapshots.Length || !MatchesIdentity(snapshots[index++], identity, null))
                return false;
        }

        return index == snapshots.Length;
    }

    private static bool MatchesIdentity(IdentitySnapshot snapshot, ClaimsIdentity identity, HashSet<ClaimsIdentity>? visited)
    {
        if (!string.Equals(snapshot.AuthenticationType, identity.AuthenticationType, StringComparison.Ordinal) ||
            !string.Equals(snapshot.NameClaimType, identity.NameClaimType, StringComparison.Ordinal) ||
            !string.Equals(snapshot.RoleClaimType, identity.RoleClaimType, StringComparison.Ordinal) ||
            !string.Equals(snapshot.BootstrapContext, identity.BootstrapContext as string, StringComparison.Ordinal))
            return false;

        var claimIndex = 0;
        foreach (var claim in identity.Claims)
        {
            if (claimIndex >= snapshot.Claims.Length)
                return false;

            var expected = snapshot.Claims[claimIndex++];
            if (!string.Equals(expected.Type, claim.Type, StringComparison.Ordinal) ||
                !string.Equals(expected.Value, claim.Value, StringComparison.Ordinal) ||
                !string.Equals(expected.ValueType, claim.ValueType, StringComparison.Ordinal) ||
                !string.Equals(expected.Issuer, claim.Issuer, StringComparison.Ordinal) ||
                !string.Equals(expected.OriginalIssuer, claim.OriginalIssuer, StringComparison.Ordinal) ||
                !PropertiesMatch(expected.Properties, claim.Properties))
                return false;
        }

        if (claimIndex != snapshot.Claims.Length)
            return false;

        if (snapshot.Actor == null)
            return identity.Actor == null;
        if (identity.Actor == null)
            return false;

        visited ??= [with(ReferenceEqualityComparer.Instance)];
        visited.Add(identity);
        return !visited.Contains(identity.Actor) && MatchesIdentity(snapshot.Actor, identity.Actor, visited);
    }

    private static bool PropertiesMatch(KeyValuePair<string, string>[]? expected, IDictionary<string, string> actual)
    {
        if (expected == null)
            return actual.Count == 0;
        if (expected.Length != actual.Count)
            return false;

        foreach (var pair in expected)
            if (!actual.TryGetValue(pair.Key, out var value) || !string.Equals(value, pair.Value, StringComparison.Ordinal))
                return false;

        return true;
    }

    private static ClaimsPrincipal MaterializeSnapshot(IdentitySnapshot[] snapshots) =>
        new(snapshots.Select(MaterializeIdentity));

    private static ClaimsIdentity MaterializeIdentity(IdentitySnapshot snapshot)
    {
        var identity = new ClaimsIdentity(
            snapshot.Claims.Select(MaterializeClaim),
            snapshot.AuthenticationType,
            snapshot.NameClaimType,
            snapshot.RoleClaimType) { BootstrapContext = snapshot.BootstrapContext };
        if (snapshot.Actor != null)
            identity.Actor = MaterializeIdentity(snapshot.Actor);
        return identity;
    }

    private static Claim MaterializeClaim(ClaimSnapshot snapshot)
    {
        var claim = new Claim(snapshot.Type, snapshot.Value, snapshot.ValueType, snapshot.Issuer, snapshot.OriginalIssuer);
        if (snapshot.Properties != null)
            foreach (var pair in snapshot.Properties)
                claim.Properties[pair.Key] = pair.Value;
        return claim;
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
