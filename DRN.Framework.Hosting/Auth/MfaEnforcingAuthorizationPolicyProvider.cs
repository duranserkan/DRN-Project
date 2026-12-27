using DRN.Framework.Hosting.Auth.Policies;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Auth;

[Singleton<IAuthorizationPolicyProvider>(RegistrationMode.Add)]
public class MfaEnforcingAuthorizationPolicyProvider(IOptions<AuthorizationOptions> options) : IAuthorizationPolicyProvider
{
    private readonly DefaultAuthorizationPolicyProvider _policyProvider = new(options);
    private readonly bool _enforceMFA = MfaAuthorization.IsMfaEnforced(options.Value);

    // This provider uses fixed authorization options. Derived providers must opt in themselves.
    public virtual bool AllowsCachingPolicies => GetType() == typeof(MfaEnforcingAuthorizationPolicyProvider);

    public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => _policyProvider.GetDefaultPolicyAsync();
    public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => _policyProvider.GetFallbackPolicyAsync();

    public async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        var policy = await _policyProvider.GetPolicyAsync(policyName);
        if (policy == null || !_enforceMFA || MfaAuthorization.IsPolicyMfaExempt(policy))
            return policy;

        var defaultPolicy = await GetDefaultPolicyAsync();
        var builder = new AuthorizationPolicyBuilder(policy);
        if (policy.AuthenticationSchemes.Count == 0)
            builder.AddAuthenticationSchemes([.. defaultPolicy.AuthenticationSchemes]);

        builder.AddRequirements([.. defaultPolicy.Requirements.Except(policy.Requirements)]);
        return builder.Build();
    }
}
