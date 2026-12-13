using System.Security.Claims;
using System.Text.Json.Serialization;
using DRN.Framework.Utils.Extensions;

namespace DRN.Framework.Utils.Auth;

public interface IScopedUser
{
    // Raw identities expose names and arbitrary claims outside the classified scalar properties.
    [Sensitive, IgnoreLog, JsonIgnore] ClaimsPrincipal? Principal { get; }
    [Sensitive, IgnoreLog, JsonIgnore] ClaimsIdentity? PrimaryIdentity { get; }

    [Sensitive(false, Justification = "Authentication outcome flag.")]
    bool Authenticated { get; }

    string? Id { get; }
    [JsonIgnore] ClaimGroup? IdClaim { get; }

    [Personal] string? Name { get; }
    [Personal, JsonIgnore] ClaimGroup? NameClaim { get; }

    [Personal] string? Email { get; }
    [Personal, JsonIgnore] ClaimGroup? EmailClaim { get; }

    //https://datatracker.ietf.org/doc/html/rfc8176#section-2
    //https://github.com/dotnet/aspnetcore/blob/b2c348b222ffd4f5f5a49ff90f5cd237d51e5231/src/Identity/Core/src/SignInManager.cs#L501
    string? Amr { get; }
    [Personal, IgnoreLog, JsonIgnore] public ClaimGroup? AmrClaim { get; }
    
    [Personal] string? AuthenticationMethod { get; }
    [Personal, JsonIgnore] ClaimGroup? AuthenticationMethodClaim { get; }

    [Personal, IgnoreLog, JsonIgnore] ClaimGroup? RoleClaim { get; }
    bool IsInRole(string role);

    [JsonIgnore] ExemptionProof? Exemption { get; }
    [JsonIgnore] string? ExemptionScheme => Exemption?.Scheme;
    [Sensitive, IgnoreLog, JsonIgnore] ClaimsPrincipal? ExemptionPrincipal => Exemption?.Principal;
    bool HasExemptionScheme => Exemption != null;

    [Sensitive, JsonIgnore] IReadOnlyDictionary<string, ClaimGroup> ClaimsByType { get; }

    ClaimGroup? FindClaimGroup(string type);
    Claim? FindClaim(string type, string value, string? issuer = null);
    IReadOnlyList<Claim> FindClaims(string type, string? issuer = null);

    bool ClaimExists(string type, string? issuer = null);
    bool ValueExists(string type, string value, string? issuer = null);
    string GetClaimValue(string claim, string? issuer = null, string defaultValue = "");
    IReadOnlyList<string> GetClaimValues(string claim, string? issuer = null);

    TValue? GetClaimParameter<TValue>(string claim, string? issuer = null, TValue? defaultValue = default) where TValue : IParsable<TValue> =>
        ParseParameter(FindClaimGroup(claim)?.GetValue(issuer), defaultValue);

    internal static TValue? ParseParameter<TValue>(string? value, TValue? fallback) where TValue : IParsable<TValue> =>
        value != null && value.TryParse<TValue>(out var result) ? result : fallback;
}
