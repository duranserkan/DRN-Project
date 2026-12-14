using System.Security.Claims;

namespace DRN.Framework.Utils.Auth;

internal static class AuthenticationFor
{
    // Match ASP.NET Core's DenyAnonymousAuthorizationRequirement semantics.
    internal static bool IsAuthenticated(ClaimsPrincipal principal) =>
        PrimaryIdentity(principal) != null;

    internal static bool IsAuthenticated(ClaimsIdentity? identity) =>
        identity?.IsAuthenticated == true;

    internal static ClaimsIdentity? PrimaryIdentity(ClaimsPrincipal? principal)
    {
        if (principal == null) return null;
        if (principal.Identity is ClaimsIdentity { IsAuthenticated: true } selected)
            return selected;

        foreach (var identity in principal.Identities)
            if (identity.IsAuthenticated)
                return identity;

        return null;
    }
}
