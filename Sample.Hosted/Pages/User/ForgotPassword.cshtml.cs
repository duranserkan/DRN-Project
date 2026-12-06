using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
[HttpLogging(HttpLoggingFields.RequestProperties)]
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

        if (!IdentityEmailDelivery.TryQueueRegistrationInstructions<SampleUser>(HttpContext, Email,
                Get.Endpoint.User.Identity.RegisterController.ConfirmEmail, passwordReset: true))
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        Requested = true;
        return RedirectToPage(Get.Page.User.ForgotPassword);
    }
}
