using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
public class ForgotPasswordModel : PageModel
{
    [BindProperty, FromForm, Required, Personal, PersonalData]
    [StringLength(IdentityApiHelper.MaxEmailLength), IdentityEmailAddress(ErrorMessage = "Enter a valid email address.")]
    [Display(Name = "Email address")]
    public string Email { get; set; } = string.Empty;

    [TempData] public bool Requested { get; set; }

    public IActionResult OnPost()
    {
        if (!ModelState.IsValid) return Page();

        var admission = IdentityEmailDelivery.QueuePasswordResetCode<SampleUser>(HttpContext, Email);
        if (admission == IdentityEmailAdmission.InvalidEmail)
        {
            ModelState.AddModelError(nameof(Email), "Enter a valid email address.");
            return Page();
        }
        if (admission == IdentityEmailAdmission.QueueUnavailable) return StatusCode(StatusCodes.Status503ServiceUnavailable);
        Requested = true;
        return RedirectToPage(Get.Page.User.ForgotPassword);
    }
}
