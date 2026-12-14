using System.Security.Claims;

namespace DRN.Framework.Utils.Auth.MFA;

/// <summary>
/// Identifies the claim type, accepted values, and optional trusted issuers that prove a completed multifactor authentication session.
/// </summary>
public sealed record MfaClaimConfig
{
    private readonly string[] _acceptedValues;
    private readonly string[] _trustedIssuers;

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
        _acceptedValues = [claimValue];
        _trustedIssuers = [];
        AcceptedValues = Array.AsReadOnly(_acceptedValues);
        TrustedIssuers = Array.AsReadOnly(_trustedIssuers);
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
            if (!ContainsOrdinal(normalizedValues, issuedClaimValue))
                throw new ArgumentException("Issued claim value must be included in acceptedValues.", nameof(issuedClaimValue));
        }

        ClaimType = claimType;
        ClaimValue = normalizedValues[0];
        IssuedClaimValue = issuedClaimValue;
        _acceptedValues = normalizedValues;
        _trustedIssuers = normalizedIssuers;
        AcceptedValues = Array.AsReadOnly(_acceptedValues);
        TrustedIssuers = Array.AsReadOnly(_trustedIssuers);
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
        MatchesValue(claimType, claimValue, StringComparison.Ordinal);

    internal bool MatchesValue(string? claimType, string? claimValue, StringComparison typeComparison) =>
        string.Equals(claimType, ClaimType, typeComparison) &&
        claimValue != null &&
        ContainsOrdinal(_acceptedValues, claimValue);

    public bool MatchesIssuer(string? issuer) =>
        _trustedIssuers.Length == 0 ||
        (issuer != null && ContainsOrdinal(_trustedIssuers, issuer));

    public bool Matches(Claim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        return MatchesValue(claim.Type, claim.Value) && MatchesIssuer(claim.Issuer);
    }

    public bool Equals(MfaClaimConfig? other) =>
        other is not null &&
        string.Equals(ClaimType, other.ClaimType, StringComparison.Ordinal) &&
        string.Equals(IssuedClaimValue, other.IssuedClaimValue, StringComparison.Ordinal) &&
        SequenceEqualOrdinal(_acceptedValues, other._acceptedValues) &&
        SequenceEqualOrdinal(_trustedIssuers, other._trustedIssuers);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ClaimType, StringComparer.Ordinal);
        hash.Add(IssuedClaimValue, StringComparer.Ordinal);
        foreach (var value in _acceptedValues)
            hash.Add(value, StringComparer.Ordinal);
        hash.Add(_acceptedValues.Length);
        foreach (var issuer in _trustedIssuers)
            hash.Add(issuer, StringComparer.Ordinal);
        hash.Add(_trustedIssuers.Length);
        return hash.ToHashCode();
    }

    private static bool SequenceEqualOrdinal(string[] left, string[] right)
    {
        if (left.Length != right.Length) return false;
        for (var i = 0; i < left.Length; i++)
            if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
                return false;
        return true;
    }

    private static bool ContainsOrdinal(string[] values, string target)
    {
        foreach (var value in values)
            if (string.Equals(value, target, StringComparison.Ordinal))
                return true;
        return false;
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
