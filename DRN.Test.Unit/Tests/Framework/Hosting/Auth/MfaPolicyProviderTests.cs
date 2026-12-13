using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Auth.Policies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Auth;

public class MfaPolicyProviderTests
{
    [Fact]
    public void Policy_Caching_Should_Require_Explicit_OptIn_For_Derived_Providers()
    {
        var options = Options.Create(new AuthorizationOptions());
        new MfaEnforcingAuthorizationPolicyProvider(options).AllowsCachingPolicies.Should().BeTrue();
        new DerivedPolicyProvider(options).AllowsCachingPolicies.Should().BeFalse();
    }

    private sealed class DerivedPolicyProvider(IOptions<AuthorizationOptions> options)
        : MfaEnforcingAuthorizationPolicyProvider(options);

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Named_Policy_Should_Include_Mfa_Once_And_Preserve_Its_Scheme(bool alreadyRequiresMfa)
    {
        var options = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
        };
        options.AddPolicy("scope-read", policy =>
        {
            policy.AuthenticationSchemes.Add("ApiKey");
            if (alreadyRequiresMfa) policy.AddRequirements(new MfaRequirement());
            policy.RequireClaim("scope", "read");
        });
        var provider = new MfaEnforcingAuthorizationPolicyProvider(Options.Create(options));

        var policy = await provider.GetPolicyAsync("scope-read");

        policy.Should().NotBeNull();
        policy.Requirements.Should().ContainSingle(requirement => requirement is MfaRequirement);
        policy.Requirements.Should().ContainSingle(requirement => requirement is ClaimsAuthorizationRequirement);
        policy.AuthenticationSchemes.Should().ContainSingle().Which.Should().Be("ApiKey");
    }

    [Theory]
    [DataInlineUnit("ApiKey", "ApiKey")]
    [DataInlineUnit(null, "Cookies")]
    public async Task Named_Policy_Should_Inherit_Default_Schemes_Only_When_None_Are_Configured(
        string? namedScheme, string expectedScheme)
    {
        var options = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder("Cookies").AddRequirements(new MfaRequirement()).Build()
        };
        options.AddPolicy("NamedPolicy", policy =>
        {
            if (namedScheme != null)
                policy.AuthenticationSchemes.Add(namedScheme);
            policy.RequireAuthenticatedUser();
        });
        var provider = new MfaEnforcingAuthorizationPolicyProvider(Options.Create(options));

        var policy = await provider.GetPolicyAsync("NamedPolicy");

        policy.Should().NotBeNull();
        policy.AuthenticationSchemes.Should().ContainSingle().Which.Should().Be(expectedScheme);
        policy.Requirements.Should().ContainSingle(requirement => requirement is MfaRequirement);
        policy.Requirements.Should().ContainSingle(requirement => requirement is DenyAnonymousAuthorizationRequirement);
    }

    [Fact]
    public async Task Exempt_Policy_Should_Not_Include_Default_Mfa_Requirement()
    {
        var options = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
        };
        options.AddPolicy(AuthPolicy.MfaExempt, policy => policy.AddRequirements(new MfaExemptRequirement()));
        var provider = new MfaEnforcingAuthorizationPolicyProvider(Options.Create(options));

        var policy = await provider.GetPolicyAsync(AuthPolicy.MfaExempt);

        policy.Should().NotBeNull();
        policy.Requirements.Should().ContainSingle(requirement => requirement is MfaExemptRequirement);
        policy.Requirements.Should().NotContain(requirement => requirement is MfaRequirement);
    }
}
