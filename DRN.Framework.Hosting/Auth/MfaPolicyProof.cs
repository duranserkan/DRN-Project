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

        var authorizeData = endpoint?.Metadata.GetOrderedMetadata<IAuthorizeData>() ?? [];
        var authorizationPolicy = endpoint?.Metadata.GetOrderedMetadata<AuthorizationPolicy>() ?? [];

        var policy = await AuthorizationPolicy.CombineAsync(provider, authorizeData, authorizationPolicy);
        var requirements = endpoint?.Metadata.GetOrderedMetadata<IAuthorizationRequirementData>() ?? [];
        if (requirements.Count > 0)
        {
            var builder = new AuthorizationPolicyBuilder();
            foreach (var data in requirements)
                builder.AddRequirements([.. data.GetRequirements()]);
            policy = policy == null ? builder.Build() : AuthorizationPolicy.Combine(policy, builder.Build());
        }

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

    internal static void Set(HttpContext context, IReadOnlyList<ExemptionProof> proofs) =>
        SetSelected(context, proofs.Select(proof => (proof.Scheme, proof)).ToArray());

    internal static void SetSelected(HttpContext context, IReadOnlyList<(string SelectedScheme, ExemptionProof Proof)> proofs) =>
        context.Items[ProofKey] = proofs;

    internal static IReadOnlyList<(string SelectedScheme, ExemptionProof Proof)> Get(HttpContext context) =>
        context.Items.TryGetValue(ProofKey, out var value) && value is IReadOnlyList<(string, ExemptionProof)> proofs ? proofs : [];

    internal static bool IsSatisfied(HttpContext? context, ClaimsPrincipal user, AuthenticationClaimConfig config, MfaExemptionOptions options) =>
        Evaluate(context, user, config, options) != MfaDecision.Required;

    internal static MfaDecision Evaluate(HttpContext? context, ClaimsPrincipal user, AuthenticationClaimConfig config, MfaExemptionOptions options)
    {
        if (MfaPrincipal.IsCompleted(user, config, out var eligible)) return MfaDecision.Completed;
        if (!eligible || context == null) return MfaDecision.Required;

        foreach (var (_, proof) in Get(context))
            if (MfaAuthorization.MatchesExemption(user, config, options, proof.Scheme, proof.Principal))
                return MfaDecision.SchemeExempt;
        return MfaDecision.Required;
    }
}
