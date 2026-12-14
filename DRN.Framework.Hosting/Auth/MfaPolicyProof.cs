using System.Security.Claims;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;

namespace DRN.Framework.Hosting.Auth;

internal enum MfaDecision { Required, Completed, SchemeExempt }

/// <summary>Request-local evidence from schemes selected by the effective endpoint policy.</summary>
internal static class MfaPolicyProof
{
    private static readonly object ProofKey = new();
    private static readonly object PolicyKey = new();
    private sealed record ResolvedPolicy(Endpoint? Endpoint, IAuthorizationPolicyProvider Provider, AuthorizationPolicy? Policy);

    internal static async Task<AuthorizationPolicy?> ResolvePolicyAsync(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<IAllowAnonymous>() != null)
            return null;

        var provider = context.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>();
        var cacheable = provider.AllowsCachingPolicies;
        if (cacheable && context.Items.TryGetValue(PolicyKey, out var value) && value is ResolvedPolicy cached &&
            ReferenceEquals(cached.Endpoint, endpoint) && ReferenceEquals(cached.Provider, provider))
            return cached.Policy;

        IEnumerable<object> metadata = endpoint == null ? [] : endpoint.Metadata;
        var policy = await AuthorizationPolicy.CombineAsync(provider, metadata);

        if (cacheable)
            context.Items[PolicyKey] = new ResolvedPolicy(endpoint, provider, policy);
        return policy;
    }

    internal static async Task<IReadOnlyList<string>> GetSchemesAsync(HttpContext context, AuthorizationPolicy policy)
    {
        if (policy.AuthenticationSchemes.Count > 0)
            return policy.AuthenticationSchemes;

        var provider = context.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>();
        var scheme = await provider.GetDefaultAuthenticateSchemeAsync();
        return scheme == null ? [] : [scheme.Name];
    }

    internal static void SetSelected(HttpContext context, IReadOnlyList<(string SelectedScheme, ExemptionProof Proof)> proofs) =>
        context.Items[ProofKey] = proofs;

    internal static IReadOnlyList<(string SelectedScheme, ExemptionProof Proof)> Get(HttpContext context) =>
        context.Items.TryGetValue(ProofKey, out var value) && value is IReadOnlyList<(string, ExemptionProof)> proofs ? proofs : [];

    internal static bool IsSatisfied(HttpContext? context, ClaimsPrincipal user, AuthenticationClaimConfig config, MfaExemptionOptions options) =>
        Evaluate(context, user, config, options) != MfaDecision.Required;

    internal static MfaDecision Evaluate(HttpContext? context, ClaimsPrincipal user, AuthenticationClaimConfig config,
        MfaExemptionOptions options, ScopedUser? projection = null)
    {
        // Only the result handler supplies a projection, immediately after selecting the policy principal.
        var completed = projection == null
            ? MfaPrincipal.IsCompleted(user, config, out var eligible)
            : MfaPrincipal.IsCompleted(projection, config, out eligible);
        if (completed) return MfaDecision.Completed;
        if (!eligible || context == null) return MfaDecision.Required;

        foreach (var (_, proof) in Get(context))
            if (MfaAuthorization.MatchesExemption(user, config, options, proof.Scheme, proof.Principal))
                return MfaDecision.SchemeExempt;
        return MfaDecision.Required;
    }
}
