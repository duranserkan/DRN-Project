namespace DRN.Framework.Hosting.Identity;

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

    /// <summary>
    /// Optional Razor page name under Pages, without the .cshtml extension.
    /// The page must use <see cref="ConfirmationResultModel"/> or a subclass, and requires <c>IPageUtils</c>
    /// (registered by <c>AddDrnHosting</c> / <c>DrnProgramBase</c>, or a custom host registration).
    /// Null disables custom browser confirmation pages.
    /// </summary>
    public string? ResultPage { get; set; }

    /// <summary>Optional local redirect after successful browser confirmation. Overrides <see cref="ResultPage"/> on success.</summary>
    public string? SuccessRedirectUrl { get; set; }

    /// <summary>Optional local redirect after failed or malformed browser confirmation. Overrides <see cref="ResultPage"/> on failure.</summary>
    public string? FailureRedirectUrl { get; set; }
}
