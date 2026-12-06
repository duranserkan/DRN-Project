using System.Security.Claims;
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
    private static readonly object CookieRenewalKey = new();

    internal static bool HasPendingCookieRenewal(HttpContext context) => context.Items.ContainsKey(CookieRenewalKey);
    internal static void ClearPendingCookieRenewal(HttpContext context) => context.Items.Remove(CookieRenewalKey);

    /// <summary>Require confirmed email for sign-in and previously issued Identity credentials.</summary>
    public static IServiceCollection AddConfirmedEmailAuthentication<TUser>(this IServiceCollection services) where TUser : class
    {
        services.AddOptions<IdentityOptions>()
            .Configure(options => options.SignIn.RequireConfirmedEmail = true)
            .Validate(options => options.SignIn.RequireConfirmedEmail, "A confirmed email is required for authentication.")
            .ValidateOnStart();
        services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, ProtectCookieValidation<TUser>);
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

    private static void ProtectCookieValidation<TUser>(CookieAuthenticationOptions options) where TUser : class
    {
        if (options.Events is ConfirmedEmailCookieEvents<TUser> && options.EventsType == null)
            return;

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
        options.Events = new ConfirmedEmailCookieEvents<TUser>
        {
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
    }

    private sealed class ConfirmedEmailCookieEvents<TUser> : CookieAuthenticationEvents where TUser : class
    {
        public override async Task CheckSlidingExpiration(CookieSlidingExpirationContext context)
        {
            CaptureIssuedPrincipal(context);
            await base.CheckSlidingExpiration(context);
            if (context.ShouldRenew) context.HttpContext.Items[CookieRenewalKey] = true;
        }

        public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
        {
            CaptureIssuedPrincipal(context);
            await base.ValidatePrincipal(context);
            if (context.ShouldRenew && context.Principal != null && context.Properties is { IssuedUtc: not null, ExpiresUtc: not null })
                context.HttpContext.Items[CookieRenewalKey] = true;
        }

        private static void CaptureIssuedPrincipal(PrincipalContext<CookieAuthenticationOptions> context)
        {
            var http = context.HttpContext;
            if (context.Principal is not { } principal || http.Features.Get<IssuedCookie<TUser>>() != null) return;
            var validators = http.RequestServices.GetServices<IConfirmedEmailTicketValidator<TUser>>();
            var users = http.RequestServices.GetRequiredService<UserManager<TUser>>();
            http.Features.Set(new IssuedCookie<TUser>(principal, users.GetUserId(principal), validators));
        }
    }

    private static void WrapIdentityScheme<TUser>(AuthenticationOptions options, string name) where TUser : class
    {
        if (!options.SchemeMap.TryGetValue(name, out var scheme) || scheme.HandlerType is not { } handlerType)
            return;

        // Identity's bearer handler is internal. Retain the host's registered handler and its named options.
        if (!handlerType.IsGenericType || handlerType.GetGenericTypeDefinition() != typeof(ConfirmedEmailHandler<,>))
            scheme.HandlerType = typeof(ConfirmedEmailHandler<,>).MakeGenericType(typeof(TUser), handlerType);
    }
}

internal sealed class IssuedCookie<TUser>(ClaimsPrincipal original, string? issuedUserId, IEnumerable<IConfirmedEmailTicketValidator<TUser>> validators)
    where TUser : class
{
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
        _authentication = null;
        return _handler.InitializeAsync(new AuthenticationScheme(scheme.Name, scheme.DisplayName, typeof(THandler)), context);
    }

    public Task<AuthenticateResult> AuthenticateAsync() => _authentication ??= AuthenticateConfirmedUserAsync();

    private async Task<AuthenticateResult> AuthenticateConfirmedUserAsync()
    {
        if (_applicationCookie)
        {
            _context!.Features.Set<IssuedCookie<TUser>>(null);
            ConfirmedEmailAuthentication.ClearPendingCookieRenewal(_context);
        }
        try
        {
            var result = await _handler.AuthenticateAsync();
            if (!result.Succeeded) return result;

            var users = services.GetRequiredService<UserManager<TUser>>();
            var user = await users.GetUserAsync(result.Principal);
            if (user != null && await users.IsEmailConfirmedAsync(user))
            {
                var cookie = _applicationCookie ? _context!.Features.Get<IssuedCookie<TUser>>() : null;
                var current = cookie != null ? await cookie.IsCurrentAsync(users, user, result.Principal) :
                    await ConfirmedEmailAuthentication.IsTicketCurrentAsync(services, user, result.Principal);
                if (current) return result;
            }
        }
        catch (Exception) when (_applicationCookie && _context?.Response.HasStarted == false &&
                                ConfirmedEmailAuthentication.HasPendingCookieRenewal(_context))
        {
            // A queued renewal would otherwise be written when the error response starts.
            await _handler.SignOutAsync(null);
            throw;
        }

        // Cookie authentication may already have queued sliding or security-stamp renewal for OnStarting.
        // A started response can neither renew nor delete the cookie.
        if (_applicationCookie && _context?.Response.HasStarted == false)
            await _handler.SignOutAsync(null);
        return AuthenticateResult.Fail("Account confirmation required.");
    }

    public Task ChallengeAsync(AuthenticationProperties? properties) => _handler.ChallengeAsync(properties);
    public Task ForbidAsync(AuthenticationProperties? properties) => _handler.ForbidAsync(properties);
    public Task SignInAsync(ClaimsPrincipal user, AuthenticationProperties? properties) => _handler.SignInAsync(user, properties);
    public Task SignOutAsync(AuthenticationProperties? properties) => _handler.SignOutAsync(properties);
}
