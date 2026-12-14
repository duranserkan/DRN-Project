using System.Globalization;
using System.Security.Claims;

namespace DRN.Framework.Utils.Auth.MFA;

/// <summary>Evaluates MFA evidence without depending on an identity provider.</summary>
public static class MfaPrincipal
{
    public static bool HasState(ClaimsPrincipal? principal, string state) =>
        principal?.Identities.Any(identity => identity.IsAuthenticated &&
                                              identity.HasClaim(ClaimConventions.AuthenticationMethod, state)) == true;

    public static bool IsRestricted(ClaimsPrincipal? principal) =>
        principal?.Identities.Any(identity => identity.IsAuthenticated && IsPending(identity)) == true;

    internal static bool IsPending(ClaimsIdentity identity) =>
        identity.HasClaim(ClaimConventions.AuthenticationMethod, MfaClaimValues.MfaInProgress) ||
        identity.HasClaim(ClaimConventions.AuthenticationMethod, MfaClaimValues.MfaSetupRequired);

    internal static (bool Setup, bool Challenge) PendingState(ClaimsPrincipal principal) =>
        (HasState(principal, MfaClaimValues.MfaSetupRequired), HasState(principal, MfaClaimValues.MfaInProgress));

    // State can come from any authenticated identity, including a secondary issuer.
    internal static bool HasScopedState(IScopedUser user, string state) =>
        user.AuthenticationMethodClaim?.Claims.Any(claim => claim.Value == state) == true;

    internal static bool IsCompleted(IScopedUser user, AuthenticationClaimConfig config, out bool eligible)
    {
        if (user is not ScopedUser scoped) return IsCompleted(user.Principal, config, out eligible);
        eligible = scoped.HasSingleAccount(config) && user.AuthenticationMethodClaim?.Claims.Any(claim =>
            claim.Value is MfaClaimValues.MfaSetupRequired or MfaClaimValues.MfaInProgress) != true;
        return eligible && user.FindClaimGroup(config.Mfa.ClaimType)?.Claims.Any(config.Mfa.Matches) == true;
    }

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

    internal static bool HasCompletionMarker(ClaimsPrincipal principal, MfaClaimConfig mfa) =>
        principal.Identities.Any(identity => identity.IsAuthenticated && identity.Claims.Any(mfa.Matches));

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
    public static bool IsPhishingResistant(ClaimsPrincipal? principal, AuthenticationClaimConfig config, string trustedIssuer,
        MfaClaimConfig assuranceClaim)
    {
        ArgumentNullException.ThrowIfNull(assuranceClaim);
        var identities = AssuranceIdentities(principal, config, trustedIssuer);
        if (assuranceClaim.ClaimType == config.Mfa.ClaimType &&
            config.Mfa.AcceptedValues.All(value => assuranceClaim.AcceptedValues.Contains(value, StringComparer.Ordinal)))
            return false;

        return identities.Any(identity => identity.Claims.Any(claim =>
            assuranceClaim.Matches(claim) && claim.Issuer == trustedIssuer));
    }

    private static IEnumerable<ClaimsIdentity> AssuranceIdentities(ClaimsPrincipal? principal, AuthenticationClaimConfig config, string trustedIssuer)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrWhiteSpace(trustedIssuer);
        if (principal == null || IsRestricted(principal) || AccountSubject(principal, config)?.Issuer != trustedIssuer)
            return [];

        return principal.Identities.Where(identity => identity.IsAuthenticated && identity.Claims.Any(claim =>
            config.Mfa.Matches(claim) && claim.Issuer == trustedIssuer));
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
