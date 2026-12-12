using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Grouped configuration for DRN ASP.NET Core Identity registration, email confirmation, MFA policies, and cookie renewal.</summary>
public sealed class DrnIdentityOptions
{
    public const string DefaultIdentityApiScheme = "Identity.BearerAndApplication";

    /// <summary>Require confirmed email for sign-in and active Identity credentials.</summary>
    [Sensitive(false, Justification = "Email confirmation requirement flag, not a user's email address.")]
    public bool RequireConfirmedEmail { get; set; } = true;

    /// <summary>Register DRN Identity MFA enrollment and challenge policies and fixed-expiry restricted cookies.</summary>
    public bool EnableMfaPolicies { get; set; } = true;

    /// <summary>Composite cookie/bearer authentication scheme used by <see cref="IdentityMfaPolicy.Enrollment"/>.</summary>
    public string IdentityApiScheme { get; set; } = DefaultIdentityApiScheme;

    /// <summary>Optional callback to customize ASP.NET Core <see cref="IdentityOptions"/> after DRN defaults.</summary>
    public Action<IdentityOptions>? ConfigureIdentity { get; set; }

    /// <summary>Email confirmation subject, browser result page/redirects, and resend queue settings.</summary>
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
