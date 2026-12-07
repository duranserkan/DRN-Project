namespace DRN.Framework.Hosting.Identity;

public sealed class IdentityConfirmationOptions
{
    /// <summary>Maximum time the resend worker waits for one delivery, including account lookup.</summary>
    public TimeSpan ResendDeliveryTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Shared route value identifying a tenant when one user type serves multiple stores on the same host and PathBase.</summary>
    public string? ResendTenantRouteParameter { get; set; }

    /// <summary>Coalesce deployment prefixes that differ only by case when the host routes them to the same store.</summary>
    public bool IgnoreResendPathBaseCase { get; set; }

    /// <summary>Subject of confirmation messages sent by the Razor email sender.</summary>
    public string Subject { get; set; } = "Confirm your email";

    /// <summary>Local sign-in destination. Use ~ for the application root. Defaults to the host's MFA login URL when available.</summary>
    public string? SignInUrl { get; set; }

    /// <summary>Local registration recovery destination. Defaults to the built-in resend form when enabled.</summary>
    public string? ResendUrl { get; set; }

    /// <summary>Optional local redirect after successful browser confirmation. By default the result page is rendered.</summary>
    public string? SuccessRedirectUrl { get; set; }
}
