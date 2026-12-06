using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
[HttpLogging(HttpLoggingFields.RequestProperties)]
public class ForgotPasswordModel(UserManager<SampleUser> users, IEmailSender<SampleUser> sender) : PageModel
{
    [BindProperty, FromForm, Required, Personal, PersonalData]
    [StringLength(IdentityApiHelper.MaxEmailLength), IdentityEmailAddress(ErrorMessage = "Enter a valid email address.")]
    [Display(Name = "Email address")]
    public string Email { get; set; } = string.Empty;

    [TempData] public bool Requested { get; set; }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();

        await IdentityPasswordRecovery.SendCodeAsync(HttpContext, users, sender, Email);
        Requested = true;
        return RedirectToPage(Get.Page.User.ForgotPassword);
    }
}
