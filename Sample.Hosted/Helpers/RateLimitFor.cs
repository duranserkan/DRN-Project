namespace Sample.Hosted.Helpers;

public static partial class Get
{
    public static partial class RateLimit
    {
        public static string? AccountPartition => Claim.Account.Id is { } id ? $"account:{id:N}" : null;
        public static string? TenantPartition => Claim.Tenant.Id is { } id ? $"tenant:{id:N}" : null;
    }
}
