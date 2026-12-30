using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Options for Identity registration, email confirmation and cookie renewal.</summary>
public sealed class DrnIdentityOptions
{
    /// <summary>Validate platform-managed key durability and protection at startup when using a custom provider.</summary>
    public Action<IServiceProvider>? ValidateDataProtection { get; set; }

    /// <summary>Optional callback to customize ASP.NET Core <see cref="IdentityOptions"/> after DRN defaults.</summary>
    public Action<IdentityOptions>? ConfigureIdentity { get; set; }

    /// <summary>Stored role required to approve recovery for another enrolled account. The user store must support roles. Null disables recovery.</summary>
    [Sensitive(false, Justification = "Configured role name for administrator approval.")]
    public string? AuthenticatorRecoveryRole { get; set; }

    /// <summary>Application cookie defaults applied by AddDrnIdentity after ASP.NET Core Identity registration.</summary>
    [Sensitive]
    public IdentityApplicationCookieOptions ApplicationCookie { get; } = new();

    /// <summary>Confirmation email subject and resend queue settings. See <see cref="DrnPageOptions.Confirmation"/> for browser responses.</summary>
    [Sensitive(false, Justification = "Email confirmation configuration options, not user data.")]
    public IdentityConfirmationOptions EmailConfirmation { get; } = new();

    /// <summary>Queue a security notice to the confirmed address after authenticator enrollment, removal or recovery code replacement.</summary>
    public bool NotifyFactorChanges { get; set; }

    /// <summary>ASP.NET Core Identity security-stamp cookie renewal settings.</summary>
    public IdentityRenewalOptions Renewal { get; } = new();
}

/// <summary>Customize the Identity.Application cookie without changing other authentication schemes.</summary>
public sealed class IdentityApplicationCookieOptions
{
    /// <summary>Apply host settings after the DRN defaults, before later ConfigureApplicationCookie callbacks.</summary>
    public Action<CookieAuthenticationOptions>? Configure { get; set; }

    /// <summary>Save the original request reference on access-denied redirects when MVC TempData is available.</summary>
    public bool PreserveAccessDeniedRequestId { get; set; } = true;
}

/// <summary>Marks the Razor page model used for application cookie login redirects.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class IdentityLoginPageAttribute : Attribute;

/// <summary>Marks the Razor page model used for application cookie logout.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class IdentityLogoutPageAttribute : Attribute;

/// <summary>Controls DRN's MFA-preserving ASP.NET Core Identity security-stamp cookie renewal wiring.</summary>
public sealed class IdentityRenewalOptions
{
    /// <summary>Enable DRN's MFA-preserving <see cref="SecurityStampValidatorOptions.OnRefreshingPrincipal"/> wrapper.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Optional callback to customize <see cref="SecurityStampValidatorOptions"/> before DRN's preservation wrapper runs.</summary>
    public Action<SecurityStampValidatorOptions, AuthenticationClaimConfig>? ConfigureSecurityStampValidator { get; set; }
}
