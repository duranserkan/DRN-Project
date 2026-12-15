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
public class ResetPasswordModel(UserManager<SampleUser> users) : PageModel
{
    [BindProperty, FromForm]
    public ResetPasswordInput Input { get; set; } = new();

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();

        var result = await IdentityPasswordRecovery.ResetAsync(users, Input.Email, Input.ResetCode, Input.NewPassword, HttpContext);
        return result.Succeeded
            ? RedirectToPage(Get.Page.User.Login)
            : this.PageWithIdentityErrors(result, SelectErrorField);
    }

    private static string SelectErrorField(IdentityError error)
    {
        if (error.Code.StartsWith("Password", StringComparison.Ordinal))
            return $"{nameof(Input)}.{nameof(Input.NewPassword)}";
        return error.Code == nameof(IdentityErrorDescriber.InvalidToken)
            ? $"{nameof(Input)}.{nameof(Input.ResetCode)}"
            : string.Empty;
    }
}

public class ResetPasswordInput
{
    [Required, Personal, PersonalData]
    [StringLength(IdentityApiHelper.MaxEmailLength), IdentityEmailAddress]
    [Display(Name = "Email address")]
    public string Email { get; set; } = string.Empty;

    [Required, Sensitive, DataType(DataType.Password)]
    [Display(Name = "Reset code")]
    [StringLength(IdentityPasswordRecovery.MaxResetCodeLength)]
    public string ResetCode { get; set; } = string.Empty;

    [Required, Sensitive, DataType(DataType.Password)]
    [Display(Name = "New password")]
    [StringLength(IdentityPasswordRecovery.MaxNewPasswordLength)]
    public string NewPassword { get; set; } = string.Empty;

    [Required, Sensitive, DataType(DataType.Password)]
    [Display(Name = "Confirm new password")]
    [StringLength(IdentityPasswordRecovery.MaxNewPasswordLength)]
    [Compare(nameof(NewPassword), ErrorMessage = "The passwords do not match.")]
    public string ConfirmPassword { get; set; } = string.Empty;
}
