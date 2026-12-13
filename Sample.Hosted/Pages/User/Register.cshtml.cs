using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;
using Sample.Hosted.Extensions;
using Sample.Hosted.Identity;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
[IdentityRequest]
public class RegisterModel(InitialAdminRegistration initialAdmin) : PageModel
{
    [BindProperty] public RegisterInput Input { get; set; } = new();

    public void OnGet()
    {
        // Intentionally empty: GET request renders registration form.
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        var result = await initialAdmin.RegisterAsync(HttpContext, Input.Email);
        if (result.QueueUnavailable)
        {
            ScopeContext.Problem.Detail = "We couldn't queue the confirmation email. Please try again later.";
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        if (!result.Succeeded) return this.ReturnPageWithUserRegisterErrors(result.IdentityResult);

        TempData[Get.TempDataKeys.StatusMessage] = InitialAdminRegistration.RegistrationAcknowledgement;
        return RedirectToPage(Get.Page.User.Login);
    }
}

public class RegisterInput
{
    [Personal, PersonalData]
    [Required, StringLength(IdentityApiHelper.MaxEmailLength), IdentityEmailAddress]
    public string Email { get; init; } = string.Empty;
}
