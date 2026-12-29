using System.Security.Claims;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth.MFA;

namespace DRN.Framework.Hosting.Auth;

public static class MfaClaimPreservation
{
    private const string AuthenticationTime = AuthClaimTypes.AuthenticationTime;

    internal static ClaimsPrincipal CopyPrincipal(ClaimsPrincipal principal) =>
        SingleIdentity(principal) is { } single
            ? new ClaimsPrincipal(single.Clone())
            : new ClaimsPrincipal(principal.Identities.Select(static identity => identity.Clone()));

    internal static bool CanPreserveDirectly(ClaimsPrincipal source, ClaimsPrincipal? target) =>
        target != null && SingleIdentity(source) is { } issued && SingleIdentity(target) is { } renewed &&
        !ReferenceEquals(issued, renewed) && HasPlainClaims(issued) && HasPlainClaims(renewed);

    internal static bool HasPlainIdentity(ClaimsPrincipal principal) =>
        SingleIdentity(principal) is { } identity && HasPlainClaims(identity);

    private static ClaimsIdentity? SingleIdentity(ClaimsPrincipal principal) =>
        principal.GetType() == typeof(ClaimsPrincipal) && principal.Identities is List<ClaimsIdentity> { Count: 1 } identities
            ? identities[0] : null;

    // Custom clones and external claims can expose different evidence from the issued snapshot.
    private static bool HasPlainClaims(ClaimsIdentity identity) =>
        identity.GetType() == typeof(ClaimsIdentity) && identity.Actor == null && identity.Claims is List<Claim> claims &&
        claims.TrueForAll(static claim => claim.GetType() == typeof(Claim));

    public static bool Preserve(ClaimsPrincipal source, ClaimsPrincipal target, AuthenticationClaimConfig config)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(config);
        if (SingleIdentity(target) is { } identity)
            return Preserve(source, identity, config);

        var targets = target.Identities is ClaimsIdentity[] array ? array : target.Identities.ToArray();
        return Preserve(source, targets.AsSpan(), config);
    }

    public static bool Preserve(ClaimsPrincipal source, ClaimsIdentity target, AuthenticationClaimConfig config)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(config);
        return Preserve(source, new ReadOnlySpan<ClaimsIdentity>(in target), config);
    }

    private static bool Preserve(ClaimsPrincipal source, ReadOnlySpan<ClaimsIdentity> targets, AuthenticationClaimConfig config)
    {
        // A factory describes the account. Only the original ticket can supply ceremony evidence.
        var (subject, ceremony, timestamp) = SelectCeremony(source, config);
        var allMatch = ceremony != null && !targets.IsEmpty;
        foreach (var target in targets)
        {
            if (ReferenceEquals(ceremony, target)) ceremony = target.Clone();
            RemoveCeremonyClaims(target, config.Mfa);
            if (allMatch && (!target.IsAuthenticated || !SubjectClaims.SameAccount(subject, SubjectClaims.Find(target, config))))
                allMatch = false;
        }

        if (!allMatch || ceremony == null)
            return false;

        foreach (var target in targets)
        {
            CopyMfaClaims(ceremony, target, config.Mfa);
            if (timestamp != null && (!MfaPrincipal.HasMatchingClaim(target.Claims, config.Mfa) || HasPairedEvidence(ceremony, timestamp, config.Mfa)))
                target.AddClaim(timestamp.Clone(target));
        }

        return true;
    }

    // The full identity can carry a security stamp alongside the transferable evidence.
    private readonly record struct SelectedCeremony(
        [property: Sensitive, IgnoreLog] Claim? Subject,
        [property: Sensitive, IgnoreLog] ClaimsIdentity? Ceremony,
        [property: Sensitive, IgnoreLog] Claim? Timestamp);

    // Methods from independent identities must never combine into stronger assurance.
    private static SelectedCeremony SelectCeremony(
        ClaimsPrincipal source, AuthenticationClaimConfig config)
    {
        var authenticated = GetAuthenticatedIdentities(source);
        if (authenticated == null || !MfaPrincipal.HasSingleAccount(authenticated, config, requireSubject: true, out var subject))
            return default;

        ClaimsIdentity? pending = null;
        var hasSetup = false;
        var hasChallenge = false;
        foreach (var identity in authenticated)
        {
            var setup = identity.HasClaim(ClaimConventions.AuthenticationMethod, MfaClaimValues.MfaSetupRequired);
            var challenge = identity.HasClaim(ClaimConventions.AuthenticationMethod, MfaClaimValues.MfaInProgress);
            hasSetup |= setup;
            hasChallenge |= challenge;
            if (setup || challenge) pending ??= identity;
        }
        if (hasSetup && hasChallenge) return default;

        var timestamp = GetAuthenticationTime(authenticated);
        var paired = timestamp != null && timestamp.Issuer == subject?.Issuer
            ? FindPairedCeremony(authenticated, timestamp, config.Mfa)
            : null;
        var ceremony = pending ?? paired ?? SelectFallbackCeremony(authenticated, config.Mfa);
        return new(subject, ceremony, timestamp);
    }

    private static List<ClaimsIdentity>? GetAuthenticatedIdentities(ClaimsPrincipal source)
    {
        List<ClaimsIdentity>? authenticated = null;
        foreach (var identity in source.Identities)
        {
            if (!identity.IsAuthenticated) continue;
            authenticated ??= [];
            authenticated.Add(identity);
        }

        return authenticated;
    }

    [SuppressMessage("SonarQube", "S3267", Justification = "A Find predicate would capture the timestamp and MFA configuration on each renewal.")]
    private static ClaimsIdentity? FindPairedCeremony(List<ClaimsIdentity> identities, Claim timestamp, MfaClaimConfig config)
    {
        foreach (var identity in identities)
            if (HasPairedEvidence(identity, timestamp, config)) return identity;

        return null;
    }

    [SuppressMessage("SonarQube", "S3267", Justification = "The direct scan avoids capturing the MFA configuration in a Find predicate.")]
    private static ClaimsIdentity SelectFallbackCeremony(List<ClaimsIdentity> identities, MfaClaimConfig config)
    {
        foreach (var identity in identities)
            if (MfaPrincipal.HasMatchingClaim(identity.Claims, config)) return identity;

        return identities[0];
    }

    public static void RemoveCeremonyClaims(ClaimsIdentity target, MfaClaimConfig config)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(config);
        List<Claim>? toRemove = null;
        foreach (var claim in target.Claims)
        {
            if (!IsCeremonyClaim(claim, config)) continue;
            toRemove ??= [];
            toRemove.Add(claim);
        }

        if (toRemove == null) return;
        foreach (var claim in toRemove)
            target.RemoveClaim(claim);
    }

    private static bool IsCeremonyClaim(Claim claim, MfaClaimConfig config) =>
        string.Equals(claim.Type, AuthenticationTime, StringComparison.OrdinalIgnoreCase) ||
        IsMethodClaim(claim) || config.MatchesValue(claim.Type, claim.Value, StringComparison.OrdinalIgnoreCase);

    private static bool IsMethodClaim(Claim claim) =>
        string.Equals(claim.Type, ClaimConventions.AuthenticationMethodReference, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(claim.Type, ClaimConventions.AuthenticationMethod, StringComparison.OrdinalIgnoreCase);

    private static void CopyMfaClaims(ClaimsIdentity identity, ClaimsIdentity target, MfaClaimConfig config)
    {
        foreach (var claim in identity.Claims)
        {
            if (!IsTransferableMfaClaim(claim, config)) continue;
            if (target.Claims.Contains(claim, ClaimComparer)) continue;
            target.AddClaim(claim.Clone(target));
        }
    }

    private static bool IsTransferableMfaClaim(Claim claim, MfaClaimConfig config)
    {
        if (string.Equals(claim.Type, AuthenticationTime, StringComparison.OrdinalIgnoreCase))
            return false;

        if (config.MatchesValue(claim.Type, claim.Value, StringComparison.OrdinalIgnoreCase))
            return claim.Type == config.ClaimType && config.MatchesIssuer(claim.Issuer);

        return IsMethodClaim(claim);
    }

    internal static EqualityComparer<Claim> ClaimComparer { get; } = EqualityComparer<Claim>.Create(
        MatchesClaim, static claim => HashCode.Combine(claim.Type, claim.Value, claim.Issuer));

    private static bool MatchesClaim(Claim? left, Claim? right)
    {
        if (left == null || right == null) return left == right;
        return left.Type == right.Type && SameEvidence(left, right);
    }

    private static bool SameEvidence(Claim left, Claim right) =>
        left.Value == right.Value && left.ValueType == right.ValueType &&
        left.Issuer == right.Issuer && left.OriginalIssuer == right.OriginalIssuer && ArePropertiesEqual(left, right);

    private static bool ArePropertiesEqual(Claim a, Claim b)
    {
        if (a.Properties.Count != b.Properties.Count) return false;
        foreach (var pair in a.Properties)
            if (!b.Properties.TryGetValue(pair.Key, out var value) || value != pair.Value)
                return false;
        return true;
    }

    private static Claim? GetAuthenticationTime(List<ClaimsIdentity> identities)
    {
        Claim? first = null;
        Claim? exact = null;
        foreach (var identity in identities)
        {
            foreach (var claim in identity.Claims)
            {
                if (!string.Equals(claim.Type, AuthenticationTime, StringComparison.OrdinalIgnoreCase)) continue;
                first ??= claim;
                if (!SameEvidence(claim, first)) return null;
                if (claim.Type == AuthenticationTime) exact ??= claim;
            }
        }

        return MfaPrincipal.ParseAuthenticationTime(exact) == null ? null : exact;
    }

    private static bool HasPairedEvidence(ClaimsIdentity identity, Claim timestamp, MfaClaimConfig config)
    {
        var hasTimestamp = false;
        var hasMfa = false;
        foreach (var claim in identity.Claims)
        {
            if (!hasTimestamp && claim.Type == AuthenticationTime && claim.Issuer == timestamp.Issuer && claim.Value == timestamp.Value)
                hasTimestamp = true;
            if (!hasMfa && config.Matches(claim) && claim.Issuer == timestamp.Issuer)
                hasMfa = true;
            if (hasTimestamp && hasMfa) return true;
        }

        return false;
    }
}
