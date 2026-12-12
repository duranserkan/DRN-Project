using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Options for Identity registration, email confirmation and cookie renewal.</summary>
public sealed class DrnIdentityOptions
{
    /// <summary>Optional callback to customize ASP.NET Core <see cref="IdentityOptions"/> after DRN defaults.</summary>
    public Action<IdentityOptions>? ConfigureIdentity { get; set; }

    /// <summary>Confirmation email subject and resend queue settings. See <see cref="DrnPageOptions.Confirmation"/> for browser responses.</summary>
    [Sensitive(false, Justification = "Email confirmation configuration options, not user data.")]
    public IdentityConfirmationOptions EmailConfirmation { get; } = new();

    /// <summary>ASP.NET Core Identity security-stamp cookie renewal settings.</summary>
    public IdentityRenewalOptions Renewal { get; } = new();
}

/// <summary>Controls DRN's MFA-preserving ASP.NET Core Identity security-stamp cookie renewal wiring.</summary>
public sealed class IdentityRenewalOptions
{
    /// <summary>Enable DRN's MFA-preserving <see cref="SecurityStampValidatorOptions.OnRefreshingPrincipal"/> wrapper.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Optional callback to customize <see cref="SecurityStampValidatorOptions"/> before DRN's preservation wrapper runs.</summary>
    public Action<SecurityStampValidatorOptions, AuthenticationClaimConfig>? ConfigureSecurityStampValidator { get; set; }
}
