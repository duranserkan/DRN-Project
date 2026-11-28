using System.Threading.RateLimiting;
using DRN.Framework.Hosting.Controllers;
using DRN.Framework.Utils.Auth;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace DRN.Framework.Hosting.RateLimiting;

/// <summary>
/// Shares a configurable sliding-window quota per authenticated user across client error controllers.
/// </summary>
public sealed class ClientErrorRateLimitRule(IScopedUser user, DrnAppFeatures features) : ScopedRateLimitRule
{
    private readonly Func<string, SlidingWindowRateLimiterOptions> _optionsFactory = _ => new()
    {
        PermitLimit = features.RateLimit.ClientErrorPermitLimit,
        Window = TimeSpan.FromSeconds(features.RateLimit.ClientErrorWindowSeconds),
        SegmentsPerWindow = 6,
        QueueLimit = 0,
        AutoReplenishment = false
    };

    /// <inheritdoc />
    public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context)
    {
        var controller = context.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
        if (!typeof(ClientErrorControllerBase).IsAssignableFrom(controller?.ControllerTypeInfo) ||
            !user.Authenticated || string.IsNullOrWhiteSpace(user.Id))
            return null;

        return RateLimitRuleResult.SlidingWindow(user.Id, _optionsFactory);
    }
}
