using System.Security.Claims;

namespace DRN.Framework.Hosting.RateLimiting;

internal static class RateLimitPartitionKeys
{
    internal static string GetPreAuthPartitionKey(HttpContext context) => GetIpPartitionKey(context);

    internal static string GetPostAuthPartitionKey(HttpContext context)
    {
        if (context.User?.Identity is ClaimsIdentity { IsAuthenticated: true } identity)
        {
            var claims = context.RequestServices?.GetService<AuthenticationClaimConfig>();
            if (SubjectClaims.Find(identity, claims) is { } subject)
                return string.IsNullOrWhiteSpace(identity.AuthenticationType)
                    ? $"user:{subject.Value}"
                    : $"user:{identity.AuthenticationType}:{subject.Value}";
        }

        // Identity.Name can change and may contain personal information.
        return GetIpPartitionKey(context);
    }

    private static string GetIpPartitionKey(HttpContext context) =>
        $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
}
