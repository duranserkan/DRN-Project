using System.Security.Claims;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity;

internal abstract class IssuedCookie
{
    protected static EqualityComparer<ClaimsIdentity> IdentityComparer { get; } = EqualityComparer<ClaimsIdentity>.Create(
        MatchesIdentity, static identity => HashCode.Combine(identity.AuthenticationType, identity.NameClaimType, identity.RoleClaimType));

    internal abstract ClaimsPrincipal Original { get; }
    internal AuthenticationTicket? SlidingRenewal { get; set; }
    internal bool ExplicitWrite { get; set; }
    internal abstract Task<bool> ValidateAsync(HttpContext http, ClaimsPrincipal principal);

    private static bool MatchesIdentity(ClaimsIdentity? issued, ClaimsIdentity? current)
    {
        if (issued == null || current == null) return issued == current;
        if (issued.AuthenticationType != current.AuthenticationType || issued.NameClaimType != current.NameClaimType ||
            issued.RoleClaimType != current.RoleClaimType || !Equals(issued.BootstrapContext, current.BootstrapContext))
            return false;

        return issued.Claims.SequenceEqual(current.Claims, MfaClaimPreservation.ClaimComparer) &&
               MatchesIdentity(issued.Actor, current.Actor);
    }
}

internal sealed class IssuedCookie<TUser> : IssuedCookie where TUser : class
{
    private readonly UserManager<TUser> _users;
    private readonly ClaimsPrincipal _original;
    private readonly string? _issuedUserId;
    private readonly IConfirmedEmailTicketValidator<TUser>[] _validators;
    private readonly CredentialSnapshot? _snapshot;
    internal override ClaimsPrincipal Original { get; }

    private readonly record struct CredentialSnapshot(
        [property: Sensitive(false, Justification = "Validator service reference.")] IdentitySessionValidator<TUser> Session,
        [property: Sensitive] string? Stamp,
        ClaimValueTicketValidator<TUser>? Host,
        [property: Sensitive] string? HostValue)
    {
        internal static CredentialSnapshot? TryCreate(ClaimsPrincipal principal, IConfirmedEmailTicketValidator<TUser>[] validators)
        {
            return validators switch
            {
                [IdentitySessionValidator<TUser> session] => ReadValues(session),
                [IdentitySessionValidator<TUser> session, ClaimValueTicketValidator<TUser> host] => ReadValues(session, host),
                _ => null
            };

            CredentialSnapshot? ReadValues(IdentitySessionValidator<TUser> session, ClaimValueTicketValidator<TUser>? host = null) =>
                MfaClaimPreservation.HasPlainIdentity(principal)
                    ? new CredentialSnapshot(session, session.ReadValue(principal), host, host?.ReadValue(principal))
                    : null;
        }

        internal bool HasChanged(ClaimsPrincipal principal) =>
            Stamp != Session.ReadValue(principal) || HostValue != Host?.ReadValue(principal);
    }

    private IssuedCookie(UserManager<TUser> users, ClaimsPrincipal original, IConfirmedEmailTicketValidator<TUser>[] validators, bool sliding)
    {
        _users = users;
        _original = original;
        _issuedUserId = users.GetUserId(original);
        _validators = validators;
        _snapshot = CredentialSnapshot.TryCreate(original, validators);
        var needsFullPrincipal = sliding || (_snapshot == null && validators.Length > 0);
        Original = needsFullPrincipal ? MfaClaimPreservation.CopyPrincipal(original) : original;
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
        var check = await CheckCookieUserAsync(http, principal);
        var user = check.HasValue ? check.Value.User : await _users.GetUserAsync(principal);
        // A mismatched provider result cannot identify the account for the rejection audit.
        if (check.HasValue && user != null && await _users.GetUserIdAsync(user) != _issuedUserId)
            user = null;
        if (user != null && await _users.IsEmailConfirmedAsync(user))
        {
            var accepted = check is { } result
                ? result.IsCurrent && await ValidateCombinedLookupAsync(user, principal)
                : await IsCurrentAsync(user, principal);
            if (accepted) return true;
        }

        await _users.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "rejected", "cookie_rejected", LogLevel.Warning, http);
        return false;
    }

    private ValueTask<CookieUserCheck<TUser>?> CheckCookieUserAsync(HttpContext http, ClaimsPrincipal principal)
    {
        // Stamp renewal can rebuild the principal. Check issued evidence first, then any changed credentials.
        if (_snapshot is not { Host: CookieUserTicketValidator<TUser> host } snapshot || _issuedUserId == null ||
            _issuedUserId != _users.GetUserId(principal))
            return default;

        return host.CheckCookieUserAsync(_users, _issuedUserId, snapshot.HostValue, http.RequestAborted);
    }

    private async Task<bool> ValidateCombinedLookupAsync(TUser user, ClaimsPrincipal principal)
    {
        // The lookup checked the issued host claim. Identity still owns lockout and stamp validation.
        if (_snapshot is not { } snapshot || !await snapshot.Session.ValidateSnapshotAsync(user, snapshot.Stamp))
            return false;
        if (_users.GetUserId(principal) != _issuedUserId) return false;

        return !snapshot.HasChanged(principal) ||
               await ConfirmedEmailAuthentication.IsTicketCurrentAsync(_validators, user, principal);
    }

    private async Task<bool> IsCurrentAsync(TUser currentUser, ClaimsPrincipal principal)
    {
        if (_issuedUserId == null) return false;
        if (_issuedUserId != _users.GetUserId(principal))
        {
            var originalUser = await _users.FindByIdAsync(_issuedUserId);
            if (originalUser == null || !await _users.IsEmailConfirmedAsync(originalUser)) return false;
            if (_validators.Length > 0 && !await ValidateIssuedAsync(originalUser)) return false;
        }
        else if (HasChanged(principal) && !await ValidateIssuedAsync(currentUser))
            return false;

        return await ConfirmedEmailAuthentication.IsTicketCurrentAsync(_validators, currentUser, principal);
    }

    private async Task<bool> ValidateIssuedAsync(TUser issuedUser)
    {
        if (_snapshot is not { } snapshot)
        {
            // Only a pending automatic renewal still needs an untouched copy after validation.
            var issued = SlidingRenewal == null ? Original : MfaClaimPreservation.CopyPrincipal(Original);
            return await ConfirmedEmailAuthentication.IsTicketCurrentAsync(_validators, issuedUser, issued);
        }

        if (!await snapshot.Session.ValidateSnapshotAsync(issuedUser, snapshot.Stamp))
            return false;
        return snapshot.Host == null || await snapshot.Host.ValidateSnapshotAsync(issuedUser, snapshot.HostValue);
    }

    private bool HasChanged(ClaimsPrincipal principal)
    {
        if (_snapshot is { } snapshot) return snapshot.HasChanged(principal);

        // General validators may observe in-place edits to any claim, its properties or its actor.
        foreach (var validator in _validators)
        {
            if (validator is not ClaimValueTicketValidator<TUser> claim)
                return !ReferenceEquals(_original, principal) || !Original.Identities.SequenceEqual(principal.Identities, IdentityComparer);
            if (!claim.HasSameValue(Original, principal)) return true;
        }
        return false;
    }
}
