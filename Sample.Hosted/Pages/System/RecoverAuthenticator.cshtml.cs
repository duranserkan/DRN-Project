using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.SharedKernel.Attributes;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Hosted.Pages.System;

[Authorize(Roles = UserRoles.SystemAdmin)]
[IdentityRequest]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class RecoverAuthenticatorModel : PageModel
{
    [BindProperty, FromForm, Required, IdentityEmailAddress, StringLength(IdentityApiHelper.MaxEmailLength), Personal]
    public string Email { get; set; } = string.Empty;

    [BindProperty, FromForm, Required, Sensitive]
    public string TwoFactorCode { get; set; } = string.Empty;

    public bool Sent { get; private set; }

    public async Task<IActionResult> OnPostAsync([FromServices] AuthenticatorRecovery<SampleUser> recovery)
    {
        if (!ModelState.IsValid) return Page();
        var status = await recovery.IssueAsync(Email, TwoFactorCode);
        if (status == AuthenticatorRecoveryStatus.Unavailable)
            return this.EmailQueueUnavailable("Recovery is unavailable. Check the audit log before trying again.");

        Sent = status == AuthenticatorRecoveryStatus.Issued;
        if (!Sent) ModelState.AddModelError(string.Empty, "Check the account and try again with a fresh authenticator code.");
        return Page();
    }
}
