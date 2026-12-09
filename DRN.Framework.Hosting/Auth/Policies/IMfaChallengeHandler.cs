using Microsoft.AspNetCore.Authorization.Policy;

namespace DRN.Framework.Hosting.Auth.Policies;

/// <summary>
/// Optional provider-neutral hook invoked when an authenticated request fails MFA enforcement,
/// allowing external IdPs (such as OIDC/Keycloak) to initiate a step-up challenge.
/// </summary>
public interface IMfaChallengeHandler
{
    /// <summary>
    /// Attempts to handle an MFA-required authorization failure (for example by issuing an OIDC step-up challenge).
    /// Return <c>true</c> if the response was handled; return <c>false</c> to fall back to standard forbid handling.
    /// </summary>
    Task<bool> TryHandleChallengeAsync(HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult);
}
