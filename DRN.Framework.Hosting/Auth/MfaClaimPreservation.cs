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
        return Preserve(source, target.Identities, config);
    }

    public static bool Preserve(ClaimsPrincipal source, ClaimsIdentity target, AuthenticationClaimConfig config)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(config);
        return Preserve(source, [target], config);
    }

    private static bool Preserve(ClaimsPrincipal source, IEnumerable<ClaimsIdentity> targets, AuthenticationClaimConfig config)
    {
        // A factory describes the account. Only the original ticket can supply ceremony evidence.
        var (subject, ceremony, timestamp) = SelectCeremony(source, config);
        var hasTarget = false;
        foreach (var target in targets)
        {
            RemoveCeremonyClaims(target, config.Mfa);
            if (ceremony == null || !target.IsAuthenticated || !SubjectClaims.SameAccount(subject, SubjectClaims.Find(target, config)))
                return false;
            hasTarget = true;
            CopyMfaClaims(ceremony, target, config.Mfa);
            if (timestamp != null && (!target.Claims.Any(config.Mfa.Matches) || HasPairedEvidence(ceremony, timestamp, config.Mfa)))
                target.AddClaim(timestamp.Clone(target));
        }
        return hasTarget;
    }

    // Methods from independent identities must never combine into stronger assurance.
    private static (Claim? Subject, ClaimsIdentity? Ceremony, Claim? Timestamp) SelectCeremony(
        ClaimsPrincipal source, AuthenticationClaimConfig config)
    {
        var identities = source.Identities.Where(identity => identity.IsAuthenticated).ToArray();
        if (!MfaPrincipal.HasSingleAccount(identities, config, requireSubject: true, out var subject))
            return default;

        var pending = identities.FirstOrDefault(MfaPrincipal.IsPending);
        if (pending != null && MfaPrincipal.PendingState(source) is (true, true)) return default;

        var timestamp = GetAuthenticationTime(identities);
        var paired = timestamp != null && timestamp.Issuer == subject?.Issuer
            ? identities.FirstOrDefault(identity => HasPairedEvidence(identity, timestamp, config.Mfa))
            : null;
        var ceremony = pending ?? paired ?? identities.FirstOrDefault(identity => identity.Claims.Any(config.Mfa.Matches)) ?? identities[0];
        return (subject, ceremony, timestamp);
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
        IsMethodClaim(claim) || config.MatchesValue(claim.Type, claim.Value);

    private static bool IsMethodClaim(Claim claim) =>
        string.Equals(claim.Type, ClaimConventions.AuthenticationMethodReference, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(claim.Type, ClaimConventions.AuthenticationMethod, StringComparison.OrdinalIgnoreCase);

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

        return IsMethodClaim(claim);
    }

    private static bool HasEquivalentClaim(ClaimsIdentity target, Claim claim) =>
        target.Claims.Any(existing => MatchesClaim(existing, claim));

    internal static bool MatchesClaim(Claim left, Claim right) =>
        left.Type == right.Type && SameEvidence(left, right);

    private static bool SameEvidence(Claim left, Claim right) =>
        left.Value == right.Value && left.ValueType == right.ValueType &&
        left.Issuer == right.Issuer && left.OriginalIssuer == right.OriginalIssuer && ArePropertiesEqual(left, right);

    private static bool ArePropertiesEqual(Claim a, Claim b) =>
        a.Properties.Count == b.Properties.Count &&
        a.Properties.All(pair => b.Properties.TryGetValue(pair.Key, out var value) && value == pair.Value);

    private static Claim? GetAuthenticationTime(ClaimsIdentity[] identities)
    {
        Claim? original = null;
        foreach (var timestamp in identities.SelectMany(identity => identity.FindAll(AuthenticationTime)))
        {
            original ??= timestamp;
            if (!SameEvidence(timestamp, original)) return null;
        }
        return MfaPrincipal.ParseAuthenticationTime(original) == null ? null : original;
    }

    private static bool HasPairedEvidence(ClaimsIdentity identity, Claim timestamp, MfaClaimConfig config) =>
        identity.Claims.Any(claim => claim.Type == AuthenticationTime && claim.Issuer == timestamp.Issuer && claim.Value == timestamp.Value) &&
        identity.Claims.Any(claim => config.Matches(claim) && claim.Issuer == timestamp.Issuer);
}
