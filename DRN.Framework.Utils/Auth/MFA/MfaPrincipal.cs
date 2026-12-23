using System.Globalization;
using System.Security.Claims;

namespace DRN.Framework.Utils.Auth.MFA;

/// <summary>Evaluates MFA evidence without depending on an identity provider.</summary>
public static class MfaPrincipal
{
    public static bool HasState(ClaimsPrincipal? principal, string state)
    {
        if (principal == null) return false;
        foreach (var identity in principal.Identities)
            if (identity.IsAuthenticated && identity.HasClaim(ClaimConventions.AuthenticationMethod, state))
                return true;
        return false;
    }

    public static bool IsRestricted(ClaimsPrincipal? principal)
    {
        if (principal == null) return false;
        foreach (var identity in principal.Identities)
            if (identity.IsAuthenticated && IsPending(identity))
                return true;
        return false;
    }

    internal static bool IsPending(ClaimsIdentity identity) =>
        identity.HasClaim(ClaimConventions.AuthenticationMethod, MfaClaimValues.MfaInProgress) ||
        identity.HasClaim(ClaimConventions.AuthenticationMethod, MfaClaimValues.MfaSetupRequired);

    internal readonly record struct PendingMfaState(bool Setup, bool Challenge);

    internal static PendingMfaState PendingState(ClaimsPrincipal principal)
    {
        var setup = false;
        var challenge = false;
        foreach (var identity in principal.Identities)
        {
            if (!identity.IsAuthenticated) continue;
            if (!setup && identity.HasClaim(ClaimConventions.AuthenticationMethod, MfaClaimValues.MfaSetupRequired))
                setup = true;
            if (!challenge && identity.HasClaim(ClaimConventions.AuthenticationMethod, MfaClaimValues.MfaInProgress))
                challenge = true;
            if (setup && challenge) break;
        }

        return new(setup, challenge);
    }

    // State can come from any authenticated identity, including a secondary issuer.
    internal static bool HasScopedState(IScopedUser user, string state)
    {
        if (user.AuthenticationMethodClaim is { } group)
        {
            foreach (var claim in group.Claims)
                if (claim.Value == state)
                    return true;
        }

        return user is not ScopedUser && (HasState(user.Principal, state) || user.AuthenticationMethod == state);
    }

    internal static bool IsCompleted(IScopedUser user, AuthenticationClaimConfig config, out bool eligible)
    {
        if (user is not ScopedUser scoped) return IsCompleted(user.Principal, config, out eligible);

        eligible = scoped.HasSingleAccount(config) && !HasPendingMethodClaim(user.AuthenticationMethodClaim);
        if (!eligible || user.FindClaimGroup(config.Mfa.ClaimType) is not { } mfaGroup)
            return false;

        return HasMatchingClaim(mfaGroup.Claims, config.Mfa);
    }

    private static bool HasPendingMethodClaim(ClaimGroup? methodGroup) =>
        methodGroup?.Claims.Any(claim => claim.Value is MfaClaimValues.MfaSetupRequired or MfaClaimValues.MfaInProgress) == true;

    public static bool IsCompleted(ClaimsPrincipal? principal, AuthenticationClaimConfig config) =>
        IsCompleted(principal, config, out _);

    internal static bool IsCompleted(ClaimsPrincipal? principal, AuthenticationClaimConfig config, out bool eligible)
    {
        ArgumentNullException.ThrowIfNull(config);
        eligible = false;
        if (principal == null || IsRestricted(principal) || !HasSingleAccount(principal, config)) return false;
        eligible = true;
        return HasCompletionMarker(principal, config.Mfa);
    }

    internal static bool HasCompletionMarker(ClaimsPrincipal principal, MfaClaimConfig mfa)
    {
        foreach (var identity in principal.Identities)
        {
            if (!identity.IsAuthenticated) continue;
            if (HasMatchingClaim(identity.Claims, mfa)) return true;
        }

        return false;
    }

    [SuppressMessage("SonarQube", "S3267", Justification = "Calling Matches directly avoids creating a delegate bound to the MFA configuration for each claim scan.")]
    internal static bool HasMatchingClaim(IEnumerable<Claim> claims, MfaClaimConfig mfa)
    {
        foreach (var claim in claims)
            if (mfa.Matches(claim)) return true;

        return false;
    }

    /// <summary>Checks completed MFA and recent authentication evidence from an explicitly trusted issuer.</summary>
    /// <remarks>
    /// The completed marker and timestamp must belong to the same authenticated identity and issuer.
    /// The age boundary is inclusive; future, missing, malformed and conflicting timestamps fail closed.
    /// auth_time describes authentication, not necessarily the last MFA verification. For recent MFA,
    /// select a timestamp whose verified-MFA meaning is guaranteed by the issuing provider.
    /// This helper does not change the default Mfa policy or issue evidence.
    /// </remarks>
    public static bool IsRecent(ClaimsPrincipal? principal, AuthenticationClaimConfig config, string trustedIssuer,
        TimeSpan maximumAge, DateTimeOffset utcNow, string authenticationTimeClaimType = AuthClaimTypes.AuthenticationTime)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(authenticationTimeClaimType);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumAge, TimeSpan.Zero);

        return AssuranceIdentities(principal, config, trustedIssuer).Any(identity =>
        {
            Claim? timestamp = null;
            foreach (var claim in identity.Claims)
            {
                if (claim.Type != authenticationTimeClaimType) continue;
                timestamp ??= claim;
                if (claim.Issuer != trustedIssuer || claim.Value != timestamp.Value ||
                    claim.ValueType != timestamp.ValueType || claim.OriginalIssuer != timestamp.OriginalIssuer)
                    return false;
            }
            if (ParseAuthenticationTime(timestamp) is not { } authenticatedAt) return false;
            return authenticatedAt <= utcNow && utcNow - authenticatedAt <= maximumAge;
        });
    }

    internal static DateTimeOffset? ParseAuthenticationTime(Claim? timestamp) =>
        long.TryParse(timestamp?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) &&
        seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    /// <summary>Checks an explicit provider-guaranteed phishing-resistant assurance marker alongside completed MFA.</summary>
    /// <remarks>
    /// Both markers must come from the trusted issuer on the same authenticated identity. The assurance
    /// marker must differ from the completed marker; generic completed MFA alone is insufficient.
    /// The caller owns the provider's assurance mapping; no method name or passkey label is inferred.
    /// </remarks>
    [SuppressMessage("SonarQube", "S3267", Justification = "The identity loop avoids an additional predicate delegate capturing assuranceClaim and trustedIssuer.")]
    public static bool IsPhishingResistant(ClaimsPrincipal? principal, AuthenticationClaimConfig config, string trustedIssuer,
        MfaClaimConfig assuranceClaim)
    {
        ArgumentNullException.ThrowIfNull(assuranceClaim);
        var identities = AssuranceIdentities(principal, config, trustedIssuer);
        if (assuranceClaim.ClaimType == config.Mfa.ClaimType &&
            config.Mfa.AcceptedValues.All(value => assuranceClaim.AcceptedValues.Contains(value, StringComparer.Ordinal)))
            return false;

        foreach (var identity in identities)
            if (HasTrustedClaim(identity, assuranceClaim, trustedIssuer)) return true;

        return false;
    }

    private static IEnumerable<ClaimsIdentity> AssuranceIdentities(ClaimsPrincipal? principal, AuthenticationClaimConfig config, string trustedIssuer)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrWhiteSpace(trustedIssuer);
        if (principal == null || IsRestricted(principal) || AccountSubject(principal, config)?.Issuer != trustedIssuer)
            return [];

        return principal.Identities.Where(identity => identity.IsAuthenticated && HasTrustedClaim(identity, config.Mfa, trustedIssuer));
    }

    private static bool HasTrustedClaim(ClaimsIdentity identity, MfaClaimConfig config, string trustedIssuer)
    {
        foreach (var claim in identity.Claims)
            if (config.Matches(claim) && claim.Issuer == trustedIssuer) return true;

        return false;
    }

    /// <summary>Multiple authenticated identities must identify the same subject and issuer.</summary>
    public static bool HasSingleAccount(ClaimsPrincipal principal, AuthenticationClaimConfig? config = null, bool requireSubject = false) =>
        HasSingleAccount(principal.Identities, config ?? AuthenticationClaimConfig.Default, requireSubject, out _);

    internal static Claim? AccountSubject(ClaimsPrincipal principal, AuthenticationClaimConfig config) =>
        HasSingleAccount(principal.Identities, config, requireSubject: true, out var subject) ? subject : null;

    internal static bool HasSingleAccount(IEnumerable<ClaimsIdentity> identities, AuthenticationClaimConfig config, bool requireSubject, out Claim? subject)
    {
        ClaimsIdentity? first = null;
        subject = null;
        foreach (var identity in identities)
        {
            if (!identity.IsAuthenticated)
                continue;
            if (first == null)
            {
                first = identity;
                subject = SubjectClaims.Find(identity, config, out var supplied);
                // Subjectless single identities remain valid for provider-neutral completion.
                // An explicit mapping, or supplied standard aliases, must be unambiguous.
                if (subject == null && (supplied || requireSubject || !config.HasDefaultSubjectMapping))
                    return false;
                continue;
            }

            if (!SubjectClaims.SameAccount(subject, SubjectClaims.Find(identity, config)))
                return false;
        }

        return first != null;
    }

    public static bool MatchesIdentity(ClaimsIdentity identity, ClaimsIdentity proof, AuthenticationClaimConfig? config = null)
    {
        config ??= AuthenticationClaimConfig.Default;
        if (!identity.IsAuthenticated || !proof.IsAuthenticated)
            return false;
        var subject = SubjectClaims.Find(identity, config, out var supplied);
        if (ReferenceEquals(identity, proof))
            return subject != null || (!supplied && config.HasDefaultSubjectMapping);

        // Callers must additionally bind authentication evidence to the selected scheme.
        return string.Equals(identity.AuthenticationType, proof.AuthenticationType, StringComparison.Ordinal) &&
               SubjectClaims.SameAccount(subject, SubjectClaims.Find(proof, config));
    }
}
