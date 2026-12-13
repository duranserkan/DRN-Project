using System.Globalization;
using System.Security.Claims;
using DRN.Framework.Utils.Auth.MFA;

namespace DRN.Framework.Hosting.Auth;

public static class MfaClaimPreservation
{
    private const string AuthenticationTime = AuthClaimTypes.AuthenticationTime;

    internal static ClaimsPrincipal CopyPrincipal(ClaimsPrincipal principal) =>
        new(principal.Identities.Select(identity => identity.Clone()));

    public static bool Preserve(ClaimsPrincipal source, ClaimsPrincipal target, AuthenticationClaimConfig config)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(config);
        return target.Identities.Any() && target.Identities.All(identity => Preserve(source, identity, config));
    }

    public static bool Preserve(ClaimsPrincipal source, ClaimsIdentity target, AuthenticationClaimConfig config)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(config);
        var identities = source.Identities.Where(identity => identity.IsAuthenticated).ToArray();

        // A factory describes the account, not the original authentication ceremony.
        RemoveCeremonyClaims(target, config.Mfa);

        // Validate the whole source before flattening identities: another account's MFA marker
        // must not become evidence for the renewed account, even when no timestamp is present.
        if (MatchingSubject(target, identities, config) is not { } subject ||
            (MfaPrincipal.HasState(source, MfaClaimValues.MfaSetupRequired) &&
             MfaPrincipal.HasState(source, MfaClaimValues.MfaInProgress)))
            return false;

        // Methods from independent identities must never combine into stronger assurance.
        var timestamp = GetAuthenticationTime(identities);
        var paired = timestamp != null && timestamp.Issuer == subject.Issuer
            ? identities.FirstOrDefault(identity => HasPairedEvidence(identity, timestamp, config.Mfa))
            : null;
        var ceremony = identities.FirstOrDefault(IsPending) ?? paired ??
                       identities.FirstOrDefault(identity => identity.Claims.Any(config.Mfa.Matches)) ??
                       identities[0];
        CopyMfaClaims(ceremony, target, config.Mfa);
        if (timestamp != null && (!target.Claims.Any(config.Mfa.Matches) || HasPairedEvidence(ceremony, timestamp, config.Mfa)))
            target.AddClaim(timestamp.Clone(target));
        return true;
    }

    public static void RemoveCeremonyClaims(ClaimsIdentity target, MfaClaimConfig config)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(config);
        foreach (var claim in target.Claims.Where(claim => IsCeremonyClaim(claim, config)).ToArray())
            target.RemoveClaim(claim);
    }

    private static bool IsCeremonyClaim(Claim claim, MfaClaimConfig config) =>
        string.Equals(claim.Type, AuthenticationTime, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(claim.Type, AuthClaimTypes.AuthenticationMethods, StringComparison.OrdinalIgnoreCase) ||
        claim.Type == ClaimTypes.AuthenticationMethod ||
        config.MatchesValue(claim.Type, claim.Value);

    private static Claim? MatchingSubject(ClaimsIdentity target, ClaimsIdentity[] identities, AuthenticationClaimConfig config)
    {
        var subject = SubjectClaims.Find(target, config);
        if (!target.IsAuthenticated || subject == null || identities.Length == 0)
            return null;

        return identities.All(identity =>
            SubjectClaims.Find(identity, config) is { } candidate &&
            candidate.Value == subject.Value &&
            candidate.Issuer == subject.Issuer) ? subject : null;
    }

    private static bool IsPending(ClaimsIdentity identity) =>
        identity.HasClaim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaInProgress) ||
        identity.HasClaim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaSetupRequired);

    private static void CopyMfaClaims(ClaimsIdentity identity, ClaimsIdentity target, MfaClaimConfig config)
    {
        foreach (var claim in identity.Claims.Where(claim => IsTransferableMfaClaim(claim, config) && !HasEquivalentClaim(target, claim)))
            target.AddClaim(claim.Clone(target));
    }

    private static bool IsTransferableMfaClaim(Claim claim, MfaClaimConfig config)
    {
        if (string.Equals(claim.Type, AuthenticationTime, StringComparison.OrdinalIgnoreCase))
            return false;

        if (config.MatchesValue(claim.Type, claim.Value))
            return config.MatchesIssuer(claim.Issuer);

        return string.Equals(claim.Type, ClaimConventions.AuthenticationMethodReference, StringComparison.OrdinalIgnoreCase) ||
               claim.Type == ClaimTypes.AuthenticationMethod;
    }

    private static bool HasEquivalentClaim(ClaimsIdentity target, Claim claim) =>
        target.Claims.Any(existing => MatchesClaim(existing, claim));

    internal static bool MatchesClaim(Claim left, Claim right) =>
        left.Type == right.Type && left.Value == right.Value && left.ValueType == right.ValueType &&
        left.Issuer == right.Issuer && left.OriginalIssuer == right.OriginalIssuer && ArePropertiesEqual(left, right);

    private static bool ArePropertiesEqual(Claim a, Claim b) =>
        a.Properties.Count == b.Properties.Count &&
        a.Properties.All(pair => b.Properties.TryGetValue(pair.Key, out var value) && value == pair.Value);

    private static Claim? GetAuthenticationTime(ClaimsIdentity[] identities)
    {
        var timestamps = identities.SelectMany(identity => identity.FindAll(AuthenticationTime)).ToArray();
        if (timestamps.Length == 0)
            return null;

        var original = timestamps[0];
        return IsValidAuthenticationTime(original) && HaveMatchingTimestamps(timestamps, original) ? original : null;
    }

    private static bool IsValidAuthenticationTime(Claim timestamp) =>
        long.TryParse(timestamp.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) &&
        seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds();

    private static bool HaveMatchingTimestamps(Claim[] timestamps, Claim original) =>
        timestamps.All(claim =>
            claim.Value == original.Value &&
            claim.ValueType == original.ValueType &&
            claim.Issuer == original.Issuer &&
            claim.OriginalIssuer == original.OriginalIssuer &&
            ArePropertiesEqual(claim, original));

    private static bool HasPairedEvidence(ClaimsIdentity identity, Claim timestamp, MfaClaimConfig config) =>
        identity.Claims.Any(claim => claim.Type == AuthenticationTime && claim.Issuer == timestamp.Issuer && claim.Value == timestamp.Value) &&
        identity.Claims.Any(claim => config.Matches(claim) && claim.Issuer == timestamp.Issuer);
}
