using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;
using Sample.Hosted.Settings;

namespace Sample.Hosted.Pages.User;

public class RegisterInput
{
    [SuppressMessage("SonarQube", "S2068", Justification = "StringLength uses this text to format a validation error displayed to the user.")]
    private const string PasswordErrorMessage = "The {0} must be at least {2} and at max {1} characters long.";
    private const string PasswordConfirmationErrorMessage = "The password and confirmation password do not match.";

    [Personal, PersonalData]
    [Required, StringLength(IdentityApiHelper.MaxEmailLength), IdentityEmailAddress(ErrorMessage = "Enter a valid email address.")]
    public string Email { get; init; } = string.Empty;

    [Required]
    [DataType(DataType.Password)]
    [StringLength(100, ErrorMessage = PasswordErrorMessage, MinimumLength = IdentitySettings.MinPasswordLength)]
    [Sensitive]
    public string Password { get; init; } = string.Empty;

    [DataType(DataType.Password)]
    [Display(Name = "Confirm password")]
    [Compare(nameof(Password), ErrorMessage = PasswordConfirmationErrorMessage)]
    [Sensitive]
    public string ConfirmPassword { get; init; } = string.Empty;
}
