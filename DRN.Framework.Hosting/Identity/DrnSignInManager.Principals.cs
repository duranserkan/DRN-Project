using System.Security.Claims;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;

namespace DRN.Framework.Hosting.Identity;

public partial class DrnSignInManager<TUser>
{
    public override async Task<ClaimsPrincipal> CreateUserPrincipalAsync(TUser user)
    {
        var principal = await base.CreateUserPrincipalAsync(user);
        var hasUnambiguousAccount = MfaPrincipal.HasSingleAccount(principal, ClaimConfig, requireSubject: true);
        var userId = await UserManager.GetUserIdAsync(user);
        if (!hasUnambiguousAccount || !principal.Identities.Any(identity => identity.IsAuthenticated &&
                identity.HasClaim(claim => claim.Type == Options.ClaimsIdentity.UserIdClaimType && claim.Value == userId)))
            throw new InvalidIdentityPrincipalException("The principal factory must identify the supplied Identity account.");

        var result = new ClaimsPrincipal(principal.Identities.Where(identity => identity.IsAuthenticated)
            .Select(identity => identity.Clone()));
        if (_refreshPrincipal.Value is not { } original)
        {
            foreach (var identity in result.Identities)
                MfaClaimPreservation.RemoveCeremonyClaims(identity, ClaimConfig.Mfa);
        }
        else if (!MfaClaimPreservation.Preserve(original, result, ClaimConfig))
            throw new System.Security.SecurityException("Cannot refresh a different or ambiguous account.");
        return result;
    }

    public override async Task SignInWithClaimsAsync(TUser user, AuthenticationProperties? authenticationProperties,
        IEnumerable<Claim> additionalClaims)
    {
        var attempt = _twoFactorAttempt.Value;
        var mfa = ClaimConfig.Mfa;
        if (_refreshPrincipal.Value != null)
            additionalClaims = [];
        else if (attempt != null || (mfa.IssuedClaimValue != null && mfa != MfaClaimConfig.AspNetIdentity))
        {
            var evidence = additionalClaims.ToList();
            var hasMarker = MapMfaClaims(evidence, mfa);
            if (hasMarker && attempt != null)
            {
                attempt.Capture(async () =>
                {
                    await OnTwoFactorSignInVerifiedAsync(user);
                    await IssueTicketAsync(user, authenticationProperties, evidence);
                });
                return;
            }
            additionalClaims = evidence;
        }
        await IssueTicketAsync(user, authenticationProperties, additionalClaims);
    }

    private static bool MapMfaClaims(List<Claim> evidence, MfaClaimConfig mfa)
    {
        var hasMarker = false;
        var originalCount = evidence.Count;
        for (var i = 0; i < originalCount; i++)
        {
            var marker = evidence[i];
            if (marker is not { Type: AuthClaimTypes.AuthenticationMethods, Value: MfaClaimValues.Amr }) continue;
            hasMarker = true;
            if (mfa.IssuedClaimValue is not { } issuedValue || mfa.MatchesValue(marker.Type, marker.Value) || !mfa.MatchesIssuer(marker.Issuer))
                continue;

            var mapped = new Claim(mfa.ClaimType, issuedValue, marker.ValueType, marker.Issuer, marker.OriginalIssuer);
            foreach (var property in marker.Properties)
                mapped.Properties.Add(property.Key, property.Value);
            evidence.Add(mapped);
        }

        return hasMarker;
    }

    private async Task IssueTicketAsync(TUser user, AuthenticationProperties? authenticationProperties, IEnumerable<Claim> evidence)
    {
        await base.SignInWithClaimsAsync(user, authenticationProperties, evidence);
        SynchronizeScopedUser(Context);
    }

    public override async Task RefreshSignInAsync(TUser user)
    {
        var principal = (await Context.AuthenticateAsync(AuthenticationScheme)).Principal;
        if (principal?.Identity?.IsAuthenticated != true)
            return;

        var hasUnambiguousAccount = MfaPrincipal.HasSingleAccount(principal, ClaimConfig, requireSubject: true);
        if (!hasUnambiguousAccount || MfaPrincipal.IsRestricted(principal) ||
            UserManager.GetUserId(principal) != await UserManager.GetUserIdAsync(user) ||
            await ValidateSecurityStampAsync(principal) is not { } currentUser ||
            await PreSignInCheck(currentUser) != null ||
            !await ConfirmedEmailAuthentication.ValidateHostTicketsAsync(Context.RequestServices, currentUser, principal))
            return;

        _refreshPrincipal.Value = MfaClaimPreservation.CopyPrincipal(principal);
        try
        {
            await base.RefreshSignInAsync(currentUser);
        }
        finally
        {
            _refreshPrincipal.Value = null;
        }
    }
}
