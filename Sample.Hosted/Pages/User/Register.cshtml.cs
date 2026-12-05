using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;
using Sample.Hosted.Extensions;
using Sample.Hosted.Settings;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
public class RegisterModel(
    UserManager<SampleUser> userManager,
    IIdentityConfirmationService confirmationService)
    : PageModel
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

        var user = new SampleUser { UserName = Input.Email, Email = Input.Email };
        var result = await userManager.CreateAsync(user, Input.Password);

        if (!result.Succeeded)
            return this.ReturnPageWithUserRegisterErrors(result);

        return await this.RedirectToLoginAfterConfirmationEmailAsync(user, userManager, confirmationService);
    }
}

public class RegisterInput
{
    [SuppressMessage("SonarQube", "S2068", Justification = "StringLength uses this text to format a validation error displayed to the user.")]
    private const string PasswordErrorMessage = "The {0} must be at least {2} and at max {1} characters long.";
    private const string PasswordConfirmationErrorMessage = "The password and confirmation password do not match.";

    [Personal, PersonalData]
    [Required] [EmailAddress] public string Email { get; init; } = string.Empty;

    [Required]
    [DataType(DataType.Password)]
    [StringLength(100, ErrorMessage = PasswordErrorMessage, MinimumLength = IdentitySettings.MinPasswordLength)]
    [Sensitive]
    public string Password { get; set; } = string.Empty;

    [DataType(DataType.Password)]
    [Display(Name = "Confirm password")]
    [Compare(nameof(Password), ErrorMessage = PasswordConfirmationErrorMessage)]
    [Sensitive]
    public string ConfirmPassword { get; set; } = string.Empty;
}
