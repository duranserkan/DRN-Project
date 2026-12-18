using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
[IdentityRequest]
public class ForgotPasswordModel : PageModel
{
    [BindProperty, FromForm, Required, Personal, PersonalData]
    [StringLength(IdentityApiHelper.MaxEmailLength), IdentityEmailAddress]
    [Display(Name = "Email address")]
    public string Email { get; set; } = string.Empty;

    [TempData] public bool Requested { get; set; }

    public IActionResult OnPost()
    {
        Requested = false;
        if (!ModelState.IsValid) return Page();

        var admission = IdentityEmailDelivery.QueuePasswordResetCode<SampleUser>(HttpContext, Email);
        if (admission == IdentityEmailAdmission.InvalidEmail)
        {
            ModelState.AddModelError(nameof(Email), "Enter a valid email address.");
            return Page();
        }
        if (admission == IdentityEmailAdmission.QueueUnavailable) return this.EmailQueueUnavailable();
        Requested = true;
        return RedirectToPage(Get.Page.User.ForgotPassword);
    }
}
