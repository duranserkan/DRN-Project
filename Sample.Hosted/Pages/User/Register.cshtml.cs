using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;
using Sample.Hosted.Extensions;
using Sample.Hosted.Identity;
using Sample.Hosted.Settings;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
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

        var result = await initialAdmin.RegisterAsync(HttpContext, Input.Email, Input.Password);
        if (!result.Succeeded) return this.ReturnPageWithUserRegisterErrors(result);

        TempData[Get.TempDataKeys.StatusMessage] = InitialAdminRegistration.RegistrationAcknowledgement;
        return RedirectToPage(Get.Page.User.Login);
    }
}

public class RegisterInput
{
    private const string LengthErrorMessage = "The {0} must be at least {2} and at max {1} characters long.";

    [Personal, PersonalData]
    [Required, StringLength(IdentityApiHelper.MaxEmailLength), IdentityEmailAddress]
    public string Email { get; init; } = string.Empty;

    [Required, DataType(DataType.Password)]
    [StringLength(100, ErrorMessage = LengthErrorMessage, MinimumLength = IdentitySettings.MinPasswordLength)]
    [Sensitive]
    public string Password { get; init; } = string.Empty;

    [DataType(DataType.Password), Display(Name = "Confirm password")]
    [Compare(nameof(Password), ErrorMessage = "The password and confirmation password do not match.")]
    [Sensitive]
    public string ConfirmPassword { get; init; } = string.Empty;
}
