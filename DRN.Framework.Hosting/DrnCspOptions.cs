using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.Builder;

namespace DRN.Framework.Hosting;

/// <summary>Named exceptions to the host's default content security policy.</summary>
public sealed class DrnCspOptions
{
    internal DrnCspOptions() { }

    internal Dictionary<string, Action<CspBuilder>> Policies { get; } = [with(StringComparer.Ordinal)];

    /// <summary>Customize the default CSP for endpoints that explicitly select this name.</summary>
    public void Add(string name, Action<CspBuilder> configure)
    {
        if (string.IsNullOrWhiteSpace(name) || name is CspFor.CspPolicySelf or CspFor.CspPolicyInline or CspFor.CspPolicySwagger)
            throw ExceptionFor.Configuration("ConfigureCspPolicies requires a nonblank, nonreserved policy name.");
        if (configure is null)
            throw ExceptionFor.Configuration($"ConfigureCspPolicies requires a callback for '{name}'.");
        if (!Policies.TryAdd(name, configure))
            throw ExceptionFor.Configuration($"ConfigureCspPolicies already defines '{name}'. Choose a unique policy name.");
    }
}
