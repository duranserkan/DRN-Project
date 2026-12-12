namespace DRN.Framework.Hosting.Identity;

/// <summary>Confirmation email delivery and resend queue settings. Configure browser responses in <see cref="DrnPageOptions.Confirmation"/>.</summary>
public sealed class IdentityConfirmationOptions
{
    /// <summary>Maximum time the resend worker waits for one delivery, including account lookup.</summary>
    public TimeSpan ResendDeliveryTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Shared route value identifying a tenant when one user type serves multiple stores on the same host and PathBase.</summary>
    public string? ResendTenantRouteParameter { get; set; }

    /// <summary>Coalesce deployment prefixes that differ only by case when the host routes them to the same store.</summary>
    public bool IgnoreResendPathBaseCase { get; set; }

    /// <summary>Subject of confirmation messages sent by the fallback email sender.</summary>
    public string Subject { get; set; } = "Confirm your email";
}
