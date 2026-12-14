using System.Collections.Frozen;
using System.Security.Claims;
using System.Text.Json.Serialization;
using DRN.Framework.Utils.Auth.MFA;

namespace DRN.Framework.Utils.Auth;

[Scoped<IScopedUser>]
public class ScopedUser(AuthenticationClaimConfig? claimConfig) : IScopedUser
{
    private readonly AuthenticationClaimConfig _claimConfig = claimConfig ?? AuthenticationClaimConfig.Default;
    private bool _hasSingleAccount;

    public ScopedUser() : this(null) { }

    private static readonly StringComparer ClaimTypeComparer = StringComparer.OrdinalIgnoreCase;

    private static readonly IReadOnlyDictionary<string, ClaimGroup> DefaultClaimsByType = FrozenDictionary<string, ClaimGroup>.Empty;

    internal static ScopedUser FromClaimsPrincipal(ClaimsPrincipal principal)
    {
        var scopedUser = new ScopedUser();
        scopedUser.SetUser(principal);

        return scopedUser;
    }

    [Sensitive, IgnoreLog, JsonIgnore]
    public ClaimsPrincipal? Principal { get; private set; }

    [Sensitive, IgnoreLog, JsonIgnore]
    public ClaimsIdentity? PrimaryIdentity { get; private set; }

    [JsonIgnore]
    public ExemptionProof? Exemption { get; private set; }

    [JsonIgnore]
    public string? ExemptionScheme => Exemption?.Scheme;

    [Sensitive, IgnoreLog, JsonIgnore]
    public ClaimsPrincipal? ExemptionPrincipal => Exemption?.Principal;

    [Sensitive(false, Justification = "Authentication outcome flag.")]
    public bool Authenticated { get; private set; }

    public string? Id => IdClaim?.GetValue();

    [JsonIgnore]
    public ClaimGroup? IdClaim { get; private set; }

    [Personal]
    public string? Name => NameClaim?.Claim.Value;

    [JsonIgnore]
    [Personal]
    public ClaimGroup? NameClaim { get; private set; }

    [Personal]
    public string? Email => EmailClaim?.Claim.Value;

    [JsonIgnore]
    [Personal]
    public ClaimGroup? EmailClaim { get; private set; }

    //https://datatracker.ietf.org/doc/html/rfc8176#section-2
    //https://github.com/dotnet/aspnetcore/blob/b2c348b222ffd4f5f5a49ff90f5cd237d51e5231/src/Identity/Core/src/SignInManager.cs#L501
    public string? Amr => AmrClaim?.GetValue();
    [Personal, IgnoreLog, JsonIgnore] public ClaimGroup? AmrClaim { get; private set; }

    [Personal]
    public string? AuthenticationMethod => AuthenticationMethodClaim?.GetValue();
    [Personal]
    [JsonIgnore] public ClaimGroup? AuthenticationMethodClaim { get; private set; }
    [Personal, IgnoreLog, JsonIgnore] public ClaimGroup? RoleClaim { get; private set; }

    public bool IsInRole(string role)
    {
        if (RoleClaim == null) return false;
        foreach (var claim in RoleClaim.Claims)
            if (claim.Value == role)
                return true;
        return false;
    }

    [Sensitive, JsonIgnore]
    public IReadOnlyDictionary<string, ClaimGroup> ClaimsByType { get; private set; } = DefaultClaimsByType;

    public ClaimGroup? FindClaimGroup(string type) => ClaimsByType.GetValueOrDefault(type);
    public Claim? FindClaim(string type, string value, string? issuer = null) => FindClaimGroup(type)?.FindClaim(value, issuer);
    public IReadOnlyList<Claim> FindClaims(string type, string? issuer = null) => FindClaimGroup(type)?.FindClaims(issuer) ?? Array.Empty<Claim>();

    public bool ClaimExists(string type, string? issuer = null) => FindClaimGroup(type)?.ClaimExists(issuer) ?? false;
    public bool ValueExists(string type, string value, string? issuer = null) => FindClaim(type, value, issuer) != null;

    public string GetClaimValue(string claim, string? issuer = null, string defaultValue = "")
        => FindClaimGroup(claim)?.GetValue(issuer) ?? defaultValue;

    public IReadOnlyList<string> GetClaimValues(string claim, string? issuer = null)
        => FindClaimGroup(claim)?.GetValues(issuer) ?? Array.Empty<string>();

    public TValue? GetClaimParameter<TValue>(string claim, string? issuer = null, TValue? defaultValue = default) where TValue : IParsable<TValue> =>
        IScopedUser.ParseParameter(FindClaimGroup(claim)?.GetValue(issuer), defaultValue);

    internal bool HasSingleAccount(AuthenticationClaimConfig config) =>
        ReferenceEquals(config.Subject, _claimConfig.Subject) ? _hasSingleAccount :
            Principal != null && MfaPrincipal.HasSingleAccount(Principal, config);

    // Id describes the primary identity. Audit attribution requires agreement across authenticated identities.
    internal string? GetVerifiedSubjectId(AuthenticationClaimConfig? config = null)
    {
        if (config == null || ReferenceEquals(config.Subject, _claimConfig.Subject))
            return _hasSingleAccount ? Id : null;
        return Principal == null ? null : MfaPrincipal.AccountSubject(Principal, config)?.Value;
    }

    internal void SetUser(ClaimsPrincipal user)
    {
        Principal = user;
        ResetDerivedState();

        var primary = AuthenticationFor.PrimaryIdentity(user);
        if (primary == null) return;

        Authenticated = true;
        PrimaryIdentity = primary;
        _hasSingleAccount = MfaPrincipal.HasSingleAccount(user.Identities, _claimConfig, requireSubject: false, out var subject);
        if (subject == null || !ReferenceEquals(subject.Subject, PrimaryIdentity))
            subject = SubjectClaims.Find(PrimaryIdentity, _claimConfig);
        IndexClaims(user.Identities, PrimaryIdentity);
        if (subject == null) return;

        var group = FindClaimGroup(subject.Type);
        IdClaim = group is { IsSingleClaim: true } && ReferenceEquals(group.Claim, subject)
            ? group : new ClaimGroup(new HashSet<Claim> { subject }, PrimaryIdentity);
    }

    private void IndexClaims(IEnumerable<ClaimsIdentity> identities, ClaimsIdentity primary)
    {
        var claimsDictionary = new Dictionary<string, HashSet<Claim>>(ClaimTypeComparer);
        HashSet<Claim>? names = null;
        HashSet<Claim>? emails = null;
        HashSet<Claim>? roles = null;
        foreach (var identity in identities)
        {
            if (!identity.IsAuthenticated) continue;
            foreach (var claim in identity.Claims)
            {
                if (claimsDictionary.TryGetValue(claim.Type, out var group))
                    group.Add(claim);
                else
                    claimsDictionary.Add(claim.Type, [claim]);

                AddIfMapped(_claimConfig.Roles, claim, ref roles);
                if (identity != primary) continue;
                AddIfMapped(_claimConfig.Name, claim, ref names);
                AddIfMapped(_claimConfig.Email, claim, ref emails);
            }
        }

        if (claimsDictionary.Count == 0)
        {
            ClaimsByType = DefaultClaimsByType;
        }
        else
        {
            var claimGroups = new Dictionary<string, ClaimGroup>(claimsDictionary.Count, ClaimTypeComparer);
            foreach (var (type, claims) in claimsDictionary)
                claimGroups.Add(type, new ClaimGroup(claims, primary));
            ClaimsByType = claimGroups.AsReadOnly();
        }
        NameClaim = ScalarClaim(names, primary);
        EmailClaim = ScalarClaim(emails, primary);
        AmrClaim = FindClaimGroup(ClaimConventions.AuthenticationMethodReference);
        AuthenticationMethodClaim = FindClaimGroup(ClaimConventions.AuthenticationMethod);
        RoleClaim = roles == null ? null : new ClaimGroup(roles, primary);
    }

    private static void AddIfMapped(AuthenticationClaimConfig.ClaimMapping mapping, Claim claim, ref HashSet<Claim>? group)
    {
        // Mapped types are case-sensitive even though general lookups ignore casing.
        if (mapping.Accepts(claim.Type)) (group ??= []).Add(claim);
    }

    private static ClaimGroup? ScalarClaim(HashSet<Claim>? claims, ClaimsIdentity primary)
    {
        if (claims == null) return null;
        if (claims.Count == 1) return new ClaimGroup(claims, primary);

        Claim? first = null;
        foreach (var claim in claims)
        {
            first ??= claim;
            if (claim.Value != first.Value || claim.Issuer != first.Issuer)
                return null;
        }

        return new ClaimGroup(claims, primary);
    }

    private void ResetDerivedState()
    {
        Authenticated = false;
        _hasSingleAccount = false;
        PrimaryIdentity = null;
        Exemption = null;
        ClaimsByType = DefaultClaimsByType;
        IdClaim = null;
        NameClaim = null;
        EmailClaim = null;
        AmrClaim = null;
        AuthenticationMethodClaim = null;
        RoleClaim = null;
    }

    internal void SetExemption(string? exemptionScheme, ClaimsPrincipal? exemptionPrincipal = null)
    {
        if (string.IsNullOrWhiteSpace(exemptionScheme) ||
            exemptionPrincipal == null ||
            !AuthenticationFor.IsAuthenticated(exemptionPrincipal))
        {
            Exemption = null;
            return;
        }

        Exemption = new ExemptionProof(exemptionScheme, exemptionPrincipal);
    }

    public bool HasExemptionScheme => Exemption != null;
}
