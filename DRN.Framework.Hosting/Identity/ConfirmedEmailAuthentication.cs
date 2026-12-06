using System.Runtime.CompilerServices;
using System.Security.Claims;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Checks a host's application cookies and bearer credentials, including the original principal during refresh.</summary>
public interface IConfirmedEmailTicketValidator<TUser> where TUser : class
{
    Task<bool> IsCurrentAsync(TUser user, ClaimsPrincipal principal);
}

public static class ConfirmedEmailAuthentication
{
    /// <summary>Require confirmed email for sign-in and previously issued Identity credentials.</summary>
    public static IServiceCollection AddConfirmedEmailAuthentication<TUser>(this IServiceCollection services) where TUser : class
    {
        services.AddOptions<IdentityOptions>()
            .Configure(options => options.SignIn.RequireConfirmedEmail = true)
            .Validate(options => options.SignIn.RequireConfirmedEmail, "A confirmed email is required for authentication.")
            .ValidateOnStart();
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
            .PostConfigure(options => IdentityApplicationCookieEvents.Wrap(options).CaptureIssuedPrincipal = IssuedCookie<TUser>.Capture)
            .Validate(options => options.EventsType == null && options.Events is IdentityApplicationCookieEvents events &&
                                 events.CaptureIssuedPrincipal == IssuedCookie<TUser>.Capture,
                "Confirmed email authentication requires its application cookie events. Set host events with ConfigureApplicationCookie.")
            .ValidateOnStart();
        return services.PostConfigure<AuthenticationOptions>(options =>
        {
            WrapIdentityScheme<TUser>(options, IdentityConstants.ApplicationScheme);
            WrapIdentityScheme<TUser>(options, IdentityConstants.BearerScheme);
        });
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

        // Identity's bearer handler is internal. Retain the host's registered handler and its named options.
        if (!handlerType.IsGenericType || handlerType.GetGenericTypeDefinition() != typeof(ConfirmedEmailHandler<,>))
            scheme.HandlerType = typeof(ConfirmedEmailHandler<,>).MakeGenericType(typeof(TUser), handlerType);
    }

    // Revoke the cookie that scheduled renewal even when the host forwards ordinary sign-outs.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "HandleSignOutAsync")]
    internal static extern Task RevokeLocalCookieAsync(CookieAuthenticationHandler handler, AuthenticationProperties properties);

    // The cookie handler suppresses renewal before calling the ticket store or raising SigningOut.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_signOutCalled")]
    internal static extern ref bool LocalSignOutCalled(CookieAuthenticationHandler handler);
}

internal sealed class IdentityApplicationCookieEvents : CookieAuthenticationEvents
{
    private enum RenewalState { Pending, Superseded }

    private static readonly object RenewalKey = new();
    internal static bool HasPendingRenewal(HttpContext context) =>
        context.Items.TryGetValue(RenewalKey, out var state) && state is RenewalState.Pending;
    internal static void ResetRenewal(HttpContext context) => context.Items.Remove(RenewalKey);

    internal Action<PrincipalContext<CookieAuthenticationOptions>>? CaptureIssuedPrincipal { get; set; }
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
            CaptureIssuedPrincipal = existingEvents?.CaptureIssuedPrincipal,
            EnforceFixedMfaDeadline = existingEvents?.EnforceFixedMfaDeadline == true,
            OnCheckSlidingExpiration = context => HostEvents(context.HttpContext).CheckSlidingExpiration(context),
            OnSigningIn = context => HostEvents(context.HttpContext).SigningIn(context),
            OnSignedIn = context => HostEvents(context.HttpContext).SignedIn(context),
            OnSigningOut = context => HostEvents(context.HttpContext).SigningOut(context),
            OnRedirectToLogin = context => HostEvents(context.HttpContext).RedirectToLogin(context),
            OnRedirectToLogout = context => HostEvents(context.HttpContext).RedirectToLogout(context),
            OnRedirectToAccessDenied = context => HostEvents(context.HttpContext).RedirectToAccessDenied(context),
            OnRedirectToReturnUrl = context => HostEvents(context.HttpContext).RedirectToReturnUrl(context),
            OnValidatePrincipal = context => HostEvents(context.HttpContext).ValidatePrincipal(context)
        };
        options.Events = wrapped;
        return wrapped;
    }

    public override Task SigningIn(CookieSigningInContext context)
    {
        if (CaptureIssuedPrincipal != null) context.HttpContext.Items[RenewalKey] = RenewalState.Superseded;
        return base.SigningIn(context);
    }

    public override Task SigningOut(CookieSigningOutContext context)
    {
        if (CaptureIssuedPrincipal != null) context.HttpContext.Items[RenewalKey] = RenewalState.Superseded;
        return base.SigningOut(context);
    }

    public override async Task CheckSlidingExpiration(CookieSlidingExpirationContext context)
    {
        CaptureIssuedPrincipal?.Invoke(context);
        await base.CheckSlidingExpiration(context);
        // A local write during a host callback takes precedence over subsequent renewal requests.
        if (context.ShouldRenew && CaptureIssuedPrincipal != null) context.HttpContext.Items.TryAdd(RenewalKey, RenewalState.Pending);
    }

    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        CaptureIssuedPrincipal?.Invoke(context);
        var fixedDeadline = EnforceFixedMfaDeadline && context.Properties.AllowRefresh == false && MfaPrincipal.IsRestricted(context.Principal);
        await base.ValidatePrincipal(context);
        if (fixedDeadline) context.ShouldRenew = false;
        if (CaptureIssuedPrincipal != null && context.ShouldRenew && context.Principal != null && context.Properties is { IssuedUtc: not null, ExpiresUtc: not null })
            context.HttpContext.Items.TryAdd(RenewalKey, RenewalState.Pending);
    }
}

internal sealed class IssuedCookie<TUser>(ClaimsPrincipal original, string? issuedUserId, IEnumerable<IConfirmedEmailTicketValidator<TUser>> validators)
    where TUser : class
{
    internal static void Capture(PrincipalContext<CookieAuthenticationOptions> context)
    {
        var http = context.HttpContext;
        if (context.Principal is not { } principal || http.Features.Get<IssuedCookie<TUser>>() != null) return;
        var validators = http.RequestServices.GetServices<IConfirmedEmailTicketValidator<TUser>>();
        var users = http.RequestServices.GetRequiredService<UserManager<TUser>>();
        http.Features.Set(new IssuedCookie<TUser>(principal, users.GetUserId(principal), validators));
    }

    // Host events can replace identities or edit claims in place. Snapshot the persisted ticket data before either can happen.
    private readonly byte[]? _issued = validators.Any() ? SerializePrincipal(original) : null;
    internal async Task<bool> IsCurrentAsync(UserManager<TUser> users, TUser currentUser, ClaimsPrincipal principal)
    {
        if (issuedUserId == null) return false;
        var issuedUser = currentUser;
        if (!string.Equals(issuedUserId, users.GetUserId(principal), StringComparison.Ordinal))
        {
            var originalUser = await users.FindByIdAsync(issuedUserId);
            if (originalUser == null || !await users.IsEmailConfirmedAsync(originalUser)) return false;
            issuedUser = originalUser;
        }
        if (_issued != null && (!ReferenceEquals(original, principal) || !_issued.AsSpan().SequenceEqual(SerializePrincipal(principal))))
        {
            var issuedPrincipal = TicketSerializer.Default.Deserialize(_issued)!.Principal;
            if (!await ConfirmedEmailAuthentication.IsTicketCurrentAsync(validators, issuedUser, issuedPrincipal))
                return false;
        }
        return await ConfirmedEmailAuthentication.IsTicketCurrentAsync(validators, currentUser, principal);
    }

    private static byte[] SerializePrincipal(ClaimsPrincipal principal) =>
        TicketSerializer.Default.Serialize(new AuthenticationTicket(principal, IdentityConstants.ApplicationScheme));
}

internal sealed class ConfirmedEmailHandler<TUser, THandler>(IServiceProvider services) : IAuthenticationSignInHandler
    where TUser : class where THandler : class, IAuthenticationSignInHandler
{
    private readonly THandler _handler = ActivatorUtilities.GetServiceOrCreateInstance<THandler>(services);
    private HttpContext? _context;
    private bool _applicationCookie;
    private Task<AuthenticateResult>? _authentication;

    public Task InitializeAsync(AuthenticationScheme scheme, HttpContext context)
    {
        _context = context;
        _applicationCookie = scheme.Name == IdentityConstants.ApplicationScheme;
        if (_applicationCookie) IdentityApplicationCookieEvents.ResetRenewal(context);
        _authentication = null;
        return _handler.InitializeAsync(new AuthenticationScheme(scheme.Name, scheme.DisplayName, typeof(THandler)), context);
    }

    public Task<AuthenticateResult> AuthenticateAsync() => _authentication ??= AuthenticateConfirmedUserAsync();

    private bool HasPendingRenewal => _applicationCookie && _context?.Response.HasStarted == false &&
                                      IdentityApplicationCookieEvents.HasPendingRenewal(_context) &&
                                      !(_handler is CookieAuthenticationHandler cookie && ConfirmedEmailAuthentication.LocalSignOutCalled(cookie));

    private async Task<AuthenticateResult> AuthenticateConfirmedUserAsync()
    {
        if (_applicationCookie)
            _context!.Features.Set<IssuedCookie<TUser>>(null);
        AuthenticateResult result;
        try
        {
            result = await _handler.AuthenticateAsync();
            if (result.Succeeded && await IsConfirmedTicketCurrentAsync(result.Principal)) return result;
        }
        catch (Exception) when (HasPendingRenewal)
        {
            // A queued renewal would otherwise be written when the error response starts.
            await RevokeApplicationCookieAsync();
            throw;
        }

        if (!result.Succeeded)
        {
            // Host validation can reject a principal after sliding renewal has been scheduled.
            if (HasPendingRenewal) await RevokeApplicationCookieAsync();
            return result;
        }

        // Cookie authentication may already have queued sliding or security-stamp renewal for OnStarting.
        // A started response can neither renew nor delete the cookie.
        if (_applicationCookie && _context?.Response.HasStarted == false)
            await RevokeApplicationCookieAsync();
        return AuthenticateResult.Fail("Account confirmation required.");
    }

    private async Task<bool> IsConfirmedTicketCurrentAsync(ClaimsPrincipal principal)
    {
        var users = services.GetRequiredService<UserManager<TUser>>();
        var user = await users.GetUserAsync(principal);
        if (user == null || !await users.IsEmailConfirmedAsync(user)) return false;

        var cookie = _applicationCookie ? _context!.Features.Get<IssuedCookie<TUser>>() : null;
        return cookie != null ? await cookie.IsCurrentAsync(users, user, principal) :
            await ConfirmedEmailAuthentication.IsTicketCurrentAsync(services, user, principal);
    }

    private Task RevokeApplicationCookieAsync()
    {
        if (_handler is CookieAuthenticationHandler cookie &&
            (cookie.Options.ForwardSignOut != null || cookie.Options.ForwardDefaultSelector != null || cookie.Options.ForwardDefault != null))
            return ConfirmedEmailAuthentication.RevokeLocalCookieAsync(cookie, new AuthenticationProperties());
        return _handler.SignOutAsync(null);
    }

    public Task ChallengeAsync(AuthenticationProperties? properties) => _handler.ChallengeAsync(properties);
    public Task ForbidAsync(AuthenticationProperties? properties) => _handler.ForbidAsync(properties);
    public Task SignInAsync(ClaimsPrincipal user, AuthenticationProperties? properties) => _handler.SignInAsync(user, properties);
    public Task SignOutAsync(AuthenticationProperties? properties) => _handler.SignOutAsync(properties);
}
