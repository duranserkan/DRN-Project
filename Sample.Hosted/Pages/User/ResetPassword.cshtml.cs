using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
[HttpLogging(HttpLoggingFields.RequestProperties)]
public class ResetPasswordModel(UserManager<SampleUser> users) : PageModel
{
    [BindProperty, FromForm]
    public ResetPasswordInput Input { get; set; } = new();

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();

        var result = await IdentityPasswordRecovery.ResetAsync(users, Input.Email, Input.ResetCode, Input.NewPassword);
        if (result.Succeeded) return RedirectToPage(Get.Page.User.Login);

        foreach (var error in result.Errors)
        {
            var field = error.Code.StartsWith("Password", StringComparison.Ordinal) ? nameof(Input.NewPassword) :
                error.Code == nameof(IdentityErrorDescriber.InvalidToken) ? nameof(Input.ResetCode) : null;
            ModelState.AddModelError(field == null ? string.Empty : $"{nameof(Input)}.{field}", error.Description);
        }
        return Page();
    }
}

public class ResetPasswordInput
{
    [Required, Personal, PersonalData]
    [StringLength(IdentityApiHelper.MaxEmailLength), IdentityEmailAddress(ErrorMessage = "Enter a valid email address.")]
    [Display(Name = "Email address")]
    public string Email { get; set; } = string.Empty;

    [Required, Sensitive, DataType(DataType.Password)]
    [Display(Name = "Reset code")]
    public string ResetCode { get; set; } = string.Empty;

    [Required, Sensitive, DataType(DataType.Password)]
    [Display(Name = "New password")]
    public string NewPassword { get; set; } = string.Empty;

    [Required, Sensitive, DataType(DataType.Password)]
    [Display(Name = "Confirm new password")]
    [Compare(nameof(NewPassword), ErrorMessage = "The passwords do not match.")]
    public string ConfirmPassword { get; set; } = string.Empty;
}
