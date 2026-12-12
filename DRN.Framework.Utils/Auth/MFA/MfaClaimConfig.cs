using System.Security.Claims;

namespace DRN.Framework.Utils.Auth.MFA;

/// <summary>
/// Identifies the claim type, accepted values, and optional trusted issuers that prove a completed multifactor authentication session.
/// </summary>
public sealed record MfaClaimConfig
{
    // TODO(MFA-07): Add per-issuer claim mappings (distinct acr/amr and authentication timestamp
    // rules per trusted issuer), provider evidence issuance, and OIDC interoperability tests
    // for assurance, freshness, forwarding, and account isolation.
    public MfaClaimConfig(string claimType, string claimValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimType);
        ArgumentException.ThrowIfNullOrWhiteSpace(claimValue);

        ClaimType = claimType;
        ClaimValue = claimValue;
        IssuedClaimValue = claimValue;
        AcceptedValues = Array.AsReadOnly<string>([claimValue]);
        TrustedIssuers = Array.AsReadOnly<string>([]);
    }

    public MfaClaimConfig(string claimType, IEnumerable<string> acceptedValues, IEnumerable<string>? trustedIssuers = null, string? issuedClaimValue = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimType);
        ArgumentNullException.ThrowIfNull(acceptedValues);

        var normalizedValues = NormalizeDistinct(acceptedValues, nameof(acceptedValues));
        if (normalizedValues.Length == 0)
            throw new ArgumentException("At least one accepted claim value is required.", nameof(acceptedValues));

        string[] normalizedIssuers = [];
        if (trustedIssuers != null)
        {
            normalizedIssuers = NormalizeDistinct(trustedIssuers, nameof(trustedIssuers));
            if (normalizedIssuers.Length == 0)
                throw new ArgumentException("At least one trusted issuer is required when trustedIssuers is specified.", nameof(trustedIssuers));
        }

        if (issuedClaimValue != null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(issuedClaimValue);
            if (!normalizedValues.Contains(issuedClaimValue, StringComparer.Ordinal))
                throw new ArgumentException("Issued claim value must be included in acceptedValues.", nameof(issuedClaimValue));
        }

        ClaimType = claimType;
        ClaimValue = normalizedValues[0];
        IssuedClaimValue = issuedClaimValue;
        AcceptedValues = Array.AsReadOnly(normalizedValues);
        TrustedIssuers = Array.AsReadOnly(normalizedIssuers);
    }

    /// <summary>
    /// ASP.NET Core Identity's default MFA marker: <c>amr=mfa</c>.
    /// </summary>
    public static MfaClaimConfig AspNetIdentity { get; } = new(ClaimConventions.AuthenticationMethodReference, MfaClaimValues.Amr);

    public string ClaimType { get; }
    public string ClaimValue { get; }
    public string? IssuedClaimValue { get; }
    public IReadOnlyList<string> AcceptedValues { get; }
    public IReadOnlyList<string> TrustedIssuers { get; }

    public bool MatchesValue(string? claimType, string? claimValue) =>
        claimType == ClaimType &&
        claimValue != null &&
        AcceptedValues.Contains(claimValue, StringComparer.Ordinal);

    public bool MatchesIssuer(string? issuer) =>
        TrustedIssuers.Count == 0 ||
        (issuer != null && TrustedIssuers.Contains(issuer, StringComparer.Ordinal));

    public bool Matches(Claim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        return MatchesValue(claim.Type, claim.Value) && MatchesIssuer(claim.Issuer);
    }

    public bool Equals(MfaClaimConfig? other) =>
        other is not null &&
        string.Equals(ClaimType, other.ClaimType, StringComparison.Ordinal) &&
        string.Equals(IssuedClaimValue, other.IssuedClaimValue, StringComparison.Ordinal) &&
        AcceptedValues.SequenceEqual(other.AcceptedValues, StringComparer.Ordinal) &&
        TrustedIssuers.SequenceEqual(other.TrustedIssuers, StringComparer.Ordinal);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ClaimType, StringComparer.Ordinal);
        hash.Add(IssuedClaimValue, StringComparer.Ordinal);
        foreach (var value in AcceptedValues)
            hash.Add(value, StringComparer.Ordinal);
        hash.Add(AcceptedValues.Count);
        foreach (var issuer in TrustedIssuers)
            hash.Add(issuer, StringComparer.Ordinal);
        hash.Add(TrustedIssuers.Count);
        return hash.ToHashCode();
    }

    [SuppressMessage("SonarQube", "S3236",
        Justification = "Invalid entries must identify the caller's acceptedValues or trustedIssuers parameter. CallerArgumentExpression would report the loop variable value.")]
    private static string[] NormalizeDistinct(IEnumerable<string> values, string paramName)
    {
        List<string> result = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];
        foreach (var value in values)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);
            if (seen.Add(value))
                result.Add(value);
        }

        return [.. result];
    }
}
