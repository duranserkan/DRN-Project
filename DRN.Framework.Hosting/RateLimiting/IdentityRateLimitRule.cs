using System.Threading.RateLimiting;
using DRN.Framework.Hosting.Middlewares;

namespace DRN.Framework.Hosting.RateLimiting;

/// <summary>Omits credential diagnostics and applies the Identity submission quota to POST requests.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class IdentityRequestAttribute : SensitiveRequestBodyAttribute;

public sealed class IdentityRateLimitRule(DrnAppFeatures features) : SingletonRateLimitRule
{
    private readonly Func<string, SlidingWindowRateLimiterOptions> _optionsFactory = _ => new()
    {
        PermitLimit = features.RateLimit.IdentityPermitLimit,
        Window = TimeSpan.FromMinutes(1),
        SegmentsPerWindow = 6,
        AutoReplenishment = false
    };

    public override RateLimitRuleResult? EvaluatePreAuth(HttpContext context) =>
        HttpMethods.IsPost(context.Request.Method) && context.GetEndpoint()?.Metadata.GetMetadata<IdentityRequestAttribute>() != null
            ? RateLimitRuleResult.SlidingWindow(RateLimitPartitionKeys.GetPreAuthPartitionKey(context), _optionsFactory)
            : null;
}
