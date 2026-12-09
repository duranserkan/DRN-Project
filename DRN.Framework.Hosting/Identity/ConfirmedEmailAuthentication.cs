using System.Security.Claims;
using DRN.Framework.SharedKernel.Attributes;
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
            .PostConfigure(options => IdentityApplicationCookieEvents.Wrap(options)
                .ConfigureConfirmedEmail(IssuedCookie<TUser>.Capture, IssuedCookie<TUser>.ValidateAsync))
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

internal sealed class IdentityApplicationCookieEvents : CookieAuthenticationEvents
{
    private static readonly object DeferredSlidingRenewalKey = new();
    private static readonly object ExplicitCookieWriteKey = new();
    private static readonly object SlidingCheckRanKey = new();

    internal Action<PrincipalContext<CookieAuthenticationOptions>>? CaptureIssuedPrincipal { get; private set; }
    internal Func<CookieValidatePrincipalContext, Task<bool>>? ValidateConfirmedEmailAsync { get; private set; }
    internal bool EnforceFixedMfaDeadline { get; set; }

    internal void ConfigureConfirmedEmail(
        Action<PrincipalContext<CookieAuthenticationOptions>> capture,
        Func<CookieValidatePrincipalContext, Task<bool>> validate)
    {
        CaptureIssuedPrincipal = capture;
        ValidateConfirmedEmailAsync = validate;
    }

    internal bool HasConfirmedEmailValidation(Action<PrincipalContext<CookieAuthenticationOptions>> capture) =>
        CaptureIssuedPrincipal == capture && ValidateConfirmedEmailAsync != null;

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
            OnValidatePrincipal = context => HostEvents(context.HttpContext).ValidatePrincipal(context)
        };
        options.Events = wrapped;
        return wrapped;
    }

    public override Task SigningIn(CookieSigningInContext context)
    {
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
        CaptureIssuedPrincipal?.Invoke(context);
        await base.CheckSlidingExpiration(context);
        // Defer sliding renewal until ValidatePrincipal succeeds so rejected or failing validations never schedule a premature cookie write.
        if (context.ShouldRenew && ValidateConfirmedEmailAsync != null)
        {
            http.Items[DeferredSlidingRenewalKey] = true;
            context.ShouldRenew = false;
        }
    }

    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var http = context.HttpContext;
        if (!http.Items.Remove(SlidingCheckRanKey))
            http.Items.Remove(ExplicitCookieWriteKey);
        CaptureIssuedPrincipal?.Invoke(context);
        var fixedDeadline = EnforceFixedMfaDeadline && context.Properties.AllowRefresh == false && MfaPrincipal.IsRestricted(context.Principal);
        await base.ValidatePrincipal(context);
        if (fixedDeadline)
            context.ShouldRenew = false;

        var deferredSlidingRenewal = http.Items.Remove(DeferredSlidingRenewalKey);
        var hasExplicitWrite = http.Items.Remove(ExplicitCookieWriteKey);

        if (context.Principal == null)
        {
            context.ShouldRenew = false;
            return;
        }

        if (ValidateConfirmedEmailAsync == null)
            return;

        if (!await ValidateConfirmedEmailAsync(context))
        {
            context.RejectPrincipal();
            context.ShouldRenew = false;
            if (!http.Response.HasStarted && !hasExplicitWrite)
                await http.SignOutAsync(context.Scheme.Name);
            return;
        }

        if (deferredSlidingRenewal && !fixedDeadline && !hasExplicitWrite && context.Properties.AllowRefresh != false)
            context.ShouldRenew = true;
    }
}

internal sealed class IssuedCookie<TUser> where TUser : class
{
    private readonly record struct ClaimSnapshot(string Type, string Value, string ValueType, string Issuer, string OriginalIssuer,
        KeyValuePair<string, string>[]? Properties);
    private readonly record struct IdentitySnapshot(
        [property: Sensitive(false, Justification = "ClaimsIdentity authentication scheme name, not credential material.")] string? AuthenticationType,
        string NameClaimType, string RoleClaimType, ClaimSnapshot[] Claims);

    private readonly ClaimsPrincipal _original;
    private readonly string? _issuedUserId;
    private readonly IConfirmedEmailTicketValidator<TUser>[] _validators;
    private readonly IdentitySnapshot[]? _issuedIdentities;

    private IssuedCookie(ClaimsPrincipal original, string? issuedUserId, IConfirmedEmailTicketValidator<TUser>[] validators)
    {
        _original = original;
        _issuedUserId = issuedUserId;
        _validators = validators;
        // Host events can replace identities or edit claims in place. Snapshot claims without binary ticket serialization.
        _issuedIdentities = validators.Length > 0 ? SnapshotIdentities(original) : null;
    }

    internal static void Capture(PrincipalContext<CookieAuthenticationOptions> context)
    {
        var http = context.HttpContext;
        if (context.Principal is not { } principal || http.Features.Get<IssuedCookie<TUser>>() != null) return;
        var validators = http.RequestServices.GetServices<IConfirmedEmailTicketValidator<TUser>>().ToArray();
        var users = http.RequestServices.GetRequiredService<UserManager<TUser>>();
        http.Features.Set(new IssuedCookie<TUser>(principal, users.GetUserId(principal), validators));
    }

    internal static async Task<bool> ValidateAsync(CookieValidatePrincipalContext context)
    {
        if (context.Principal is not { } principal)
            return false;

        var services = context.HttpContext.RequestServices;
        var users = services.GetRequiredService<UserManager<TUser>>();
        var user = await users.GetUserAsync(principal);
        if (user == null || !await users.IsEmailConfirmedAsync(user))
            return false;

        var cookie = context.HttpContext.Features.Get<IssuedCookie<TUser>>();
        return cookie != null
            ? await cookie.IsCurrentAsync(users, user, principal)
            : await ConfirmedEmailAuthentication.IsTicketCurrentAsync(services, user, principal);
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

        if (_issuedIdentities != null && (!ReferenceEquals(_original, principal) || !MatchesSnapshot(_issuedIdentities, principal)))
        {
            var issuedPrincipal = MaterializeSnapshot(_issuedIdentities);
            if (!await ConfirmedEmailAuthentication.IsTicketCurrentAsync(_validators, issuedUser, issuedPrincipal))
                return false;
        }

        return await ConfirmedEmailAuthentication.IsTicketCurrentAsync(_validators, currentUser, principal);
    }

    private static IdentitySnapshot[] SnapshotIdentities(ClaimsPrincipal principal) =>
        principal.Identities.Select(identity => new IdentitySnapshot(
            identity.AuthenticationType,
            identity.NameClaimType,
            identity.RoleClaimType,
            identity.Claims.Select(claim => new ClaimSnapshot(
                claim.Type, claim.Value, claim.ValueType, claim.Issuer, claim.OriginalIssuer,
                claim.Properties.Count == 0 ? null : claim.Properties.ToArray())).ToArray())).ToArray();

    private static bool MatchesSnapshot(IdentitySnapshot[] snapshots, ClaimsPrincipal principal)
    {
        var index = 0;
        foreach (var identity in principal.Identities)
        {
            if (index >= snapshots.Length)
                return false;

            var snapshot = snapshots[index++];
            if (!string.Equals(snapshot.AuthenticationType, identity.AuthenticationType, StringComparison.Ordinal) ||
                !string.Equals(snapshot.NameClaimType, identity.NameClaimType, StringComparison.Ordinal) ||
                !string.Equals(snapshot.RoleClaimType, identity.RoleClaimType, StringComparison.Ordinal))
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
        }

        return index == snapshots.Length;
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
        new(snapshots.Select(snapshot => new ClaimsIdentity(
            snapshot.Claims.Select(MaterializeClaim),
            snapshot.AuthenticationType,
            snapshot.NameClaimType,
            snapshot.RoleClaimType)));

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
            return AuthenticateResult.Fail("Account confirmation required.");

        return result;
    }

    public Task ChallengeAsync(AuthenticationProperties? properties) => _handler.ChallengeAsync(properties);
    public Task ForbidAsync(AuthenticationProperties? properties) => _handler.ForbidAsync(properties);
    public Task SignInAsync(ClaimsPrincipal user, AuthenticationProperties? properties) => _handler.SignInAsync(user, properties);
    public Task SignOutAsync(AuthenticationProperties? properties) => _handler.SignOutAsync(properties);
}
