using System.Collections.Frozen;
using System.Security.Claims;
using System.Text.Json.Serialization;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Extensions;

namespace DRN.Framework.Utils.Auth;

[Scoped<IScopedUser>]
public class ScopedUser(AuthenticationClaimConfig? claimConfig) : IScopedUser
{
    private readonly AuthenticationClaimConfig _claimConfig = claimConfig ?? AuthenticationClaimConfig.Default;
    private bool _hasSingleAccount;

    public ScopedUser() : this(null) { }

    private static readonly StringComparer ClaimTypeComparer = StringComparer.OrdinalIgnoreCase;

    private static readonly IReadOnlyDictionary<string, ClaimGroup> DefaultClaimsByType = new Dictionary<string, ClaimGroup>(0).ToFrozenDictionary(ClaimTypeComparer);

    internal static ScopedUser FromClaimsPrincipal(ClaimsPrincipal principal) => FromClaimsPrincipal(principal, AuthenticationClaimConfig.Default);

    private static ScopedUser FromClaimsPrincipal(ClaimsPrincipal principal, AuthenticationClaimConfig claimConfig)
    {
        var scopedUser = new ScopedUser(claimConfig);
        scopedUser.SetUser(principal);

        return scopedUser;
    }

    [JsonIgnore]
    public ClaimsPrincipal? Principal { get; private set; }

    [JsonIgnore]
    public ClaimsIdentity? PrimaryIdentity { get; private set; }

    [JsonIgnore]
    public ExemptionProof? Exemption { get; private set; }

    [JsonIgnore]
    public string? ExemptionScheme => Exemption?.Scheme;

    [JsonIgnore]
    public ClaimsPrincipal? ExemptionPrincipal => Exemption?.Principal;

    [Sensitive(false, Justification = "Authentication outcome flag.")]
    public bool Authenticated { get; private set; }

    public string? Id => IdClaim?.GetValue();

    [JsonIgnore]
    public ClaimGroup? IdClaim { get; private set; }

    [Personal]
    public string? Name => NameClaim?.Claim.Value;

    [JsonIgnore]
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

    public bool IsInRole(string role) => RoleClaim?.Claims.Any(claim => claim.Value == role) == true;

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

    public TValue? GetClaimParameter<TValue>(string claim, string? issuer = null, TValue? defaultValue = default) where TValue : IParsable<TValue>
    {
        var claimValue = FindClaimGroup(claim)?.GetValue(issuer);
        if (claimValue is null)
            return defaultValue;

        return claimValue.TryParse<TValue>(out var result) ? result : defaultValue;
    }

    internal bool HasSingleAccount(AuthenticationClaimConfig config) =>
        ReferenceEquals(config.Subject, _claimConfig.Subject) ? _hasSingleAccount :
            Principal != null && MfaPrincipal.HasSingleAccount(Principal, config);

    internal void SetUser(ClaimsPrincipal user)
    {
        Principal = user;
        ResetDerivedState();

        var authenticatedIdentities = user.Identities.Where(AuthenticationFor.IsAuthenticated).ToArray();
        Authenticated = authenticatedIdentities.Length != 0;
        if (!Authenticated) return;

        PrimaryIdentity = user.Identity as ClaimsIdentity;
        if (!AuthenticationFor.IsAuthenticated(PrimaryIdentity))
            PrimaryIdentity = authenticatedIdentities[0];

        _hasSingleAccount = MfaPrincipal.HasSingleAccount(user, _claimConfig, requireSubject: false, out var subject);
        if (PrimaryIdentity != authenticatedIdentities[0]) subject = SubjectClaims.Find(PrimaryIdentity!, _claimConfig);
        IdClaim = subject == null ? null : new ClaimGroup(new HashSet<Claim> { subject }, PrimaryIdentity!);
        IndexClaims(authenticatedIdentities, PrimaryIdentity!);
    }

    private void IndexClaims(ClaimsIdentity[] identities, ClaimsIdentity primary)
    {
        var claimsDictionary = new Dictionary<string, HashSet<Claim>>(ClaimTypeComparer);
        HashSet<Claim> names = [];
        HashSet<Claim> emails = [];
        HashSet<Claim> roles = [];
        foreach (var identity in identities)
        {
            foreach (var claim in identity.Claims)
            {
                if (claimsDictionary.TryGetValue(claim.Type, out var group))
                    group.Add(claim);
                else
                    claimsDictionary.Add(claim.Type, [claim]);

                // Mapped types are case-sensitive even though general lookups ignore casing.
                if (_claimConfig.Roles.Accepts(claim.Type)) roles.Add(claim);
                if (identity != primary) continue;
                if (_claimConfig.Name.Accepts(claim.Type)) names.Add(claim);
                if (_claimConfig.Email.Accepts(claim.Type)) emails.Add(claim);
            }
        }

        ClaimsByType = claimsDictionary.ToFrozenDictionary(pair => pair.Key, pair => new ClaimGroup(pair.Value, primary), ClaimTypeComparer);
        NameClaim = ScalarClaim(names, primary);
        EmailClaim = ScalarClaim(emails, primary);
        AmrClaim = FindClaimGroup(ClaimConventions.AuthenticationMethodReference);
        AuthenticationMethodClaim = FindClaimGroup(ClaimConventions.AuthenticationMethod);
        RoleClaim = roles.Count == 0 ? null : new ClaimGroup(roles, primary);
    }

    private static ClaimGroup? ScalarClaim(HashSet<Claim> claims, ClaimsIdentity primary)
    {
        var first = claims.FirstOrDefault();
        return first != null && claims.All(claim => claim.Value == first.Value && claim.Issuer == first.Issuer)
            ? new ClaimGroup(claims, primary) : null;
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
            !exemptionPrincipal.Identities.Any(AuthenticationFor.IsAuthenticated))
        {
            Exemption = null;
            return;
        }

        Exemption = new ExemptionProof(exemptionScheme, exemptionPrincipal);
    }

    public bool HasExemptionScheme => Exemption != null;
}
