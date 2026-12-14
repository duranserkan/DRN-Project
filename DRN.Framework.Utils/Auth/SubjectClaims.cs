using System.Security.Claims;

namespace DRN.Framework.Utils.Auth;

/// <summary>Resolves account evidence without accepting conflicting subject aliases.</summary>
public static class SubjectClaims
{
    public static Claim? Find(ClaimsIdentity identity, AuthenticationClaimConfig? config = null) =>
        Find(identity, config ?? AuthenticationClaimConfig.Default, out _);

    internal static Claim? Find(ClaimsIdentity identity, AuthenticationClaimConfig config, out bool supplied)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var mapping = config.Subject;
        Claim? first = null;
        Claim? canonical = null;
        Claim? alias = null;
        supplied = false;
        foreach (var claim in identity.Claims)
        {
            // Identity may read a case variant first. It must agree even when it cannot supply the subject.
            if (!mapping.MatchesIgnoringCase(claim.Type)) continue;
            supplied = true;
            first ??= claim;
            if (!SameAccount(first, claim)) return null;
            if (claim.Type == mapping.Type) canonical ??= claim;
            else if (mapping.Accepts(claim.Type)) alias ??= claim;
        }

        return string.IsNullOrWhiteSpace(first?.Value) ? null : canonical ?? alias;
    }

    internal static bool SameAccount(Claim? left, Claim? right) =>
        left != null && right != null && left.Value == right.Value && left.Issuer == right.Issuer;
}
