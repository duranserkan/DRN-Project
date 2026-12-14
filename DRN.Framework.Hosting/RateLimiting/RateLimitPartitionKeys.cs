using DRN.Framework.Utils.Auth.MFA;

namespace DRN.Framework.Hosting.RateLimiting;

internal static class RateLimitPartitionKeys
{
    internal static string GetPreAuthPartitionKey(HttpContext context) => GetIpPartitionKey(context);

    internal static string GetPostAuthPartitionKey(HttpContext context)
    {
        if (context.User is { } principal)
        {
            var claims = context.RequestServices?.GetService<AuthenticationClaimConfig>() ?? AuthenticationClaimConfig.Default;
            if (MfaPrincipal.AccountSubject(principal, claims) is { } subject)
            {
                var authenticationType = AuthenticationFor.PrimaryIdentity(principal)?.AuthenticationType;
                return string.IsNullOrWhiteSpace(authenticationType)
                    ? $"user:{subject.Value}"
                    : $"user:{authenticationType}:{subject.Value}";
            }
        }

        // Identity.Name can change and may contain personal information.
        return GetIpPartitionKey(context);
    }

    private static string GetIpPartitionKey(HttpContext context) =>
        $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
}
