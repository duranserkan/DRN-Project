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
    SignInManager<SampleUser> signInManager,
    IIdentityConfirmationService confirmationService,
    TimeProvider timeProvider)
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

        if (!await signInManager.CanSignInAsync(user))
        {
            List<string> requiredConfirmations = [];

            // DefaultUserConfirmation only checks email for RequireConfirmedAccount
            var signIn = signInManager.Options.SignIn;
            var isEmailConfirmationRequired = signIn.RequireConfirmedAccount || signIn.RequireConfirmedEmail;
            if (isEmailConfirmationRequired)
            {
                var storedEmail = await userManager.GetEmailAsync(user);
                if (string.IsNullOrEmpty(storedEmail))
                    throw new InvalidOperationException("Email confirmation requires a stored email address.");
                await confirmationService.SendConfirmationEmailAsync(
                    user, userManager, HttpContext, Get.Endpoint.User.Identity.RegisterController.ConfirmEmail, storedEmail);
                requiredConfirmations.Add("email");
            }

            if (signIn.RequireConfirmedPhoneNumber)
                requiredConfirmations.Add("phone number");

            TempData[Get.TempDataKeys.StatusMessage] = requiredConfirmations.Count > 0
                ? $"Registration successful. Account confirmation is required. Please check your {string.Join(" and ", requiredConfirmations)} to confirm your account."
                : "Registration successful. Account confirmation is required before signing in.";
            return RedirectToPage(Get.Page.User.Login);
        }

        return await this.RedirectToEnableAuthenticator(signInManager, user, timeProvider);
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
