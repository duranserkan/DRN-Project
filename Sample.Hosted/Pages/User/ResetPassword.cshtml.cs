using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
[IdentityRequest]
[NoReferrer]
[EmailLinkAntiforgery]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public class ResetPasswordModel(UserManager<SampleUser> users) : PageModel
{
    [BindProperty, FromForm]
    public ResetPasswordInput Input { get; set; } = new();

    [Personal] public string? AccountEmail { get; private set; }

    public async Task OnGetAsync([FromQuery] string? ticket)
    {
        var link = PasswordResetLink.ReadTicket<SampleUser>(HttpContext.RequestServices, ticket);
        if (ticket == null || link == null || !await link.IsValidAsync(users)) return;

        Input.Ticket = ticket;
        AccountEmail = link.Email;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var link = PasswordResetLink.ReadTicket<SampleUser>(HttpContext.RequestServices, Input.Ticket);
        if (link == null) return Page();
        if (!ModelState.IsValid)
        {
            if (await link.IsValidAsync(users)) AccountEmail = link.Email;
            return Page();
        }

        var result = await IdentityPasswordRecovery.ResetAsync(users, link.Email, link.Code, Input.NewPassword, HttpContext);
        if (!result.Succeeded)
        {
            if (result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.InvalidToken))) return Page();
            AccountEmail = link.Email;
            return this.PageWithIdentityErrors(result, SelectErrorField);
        }

        TempData[Get.TempDataKeys.StatusMessage] = "Password saved. Log in with your new password.";
        return RedirectToPage(Get.Page.User.Login);
    }

    private static string SelectErrorField(IdentityError error)
    {
        if (error.Code.StartsWith("Password", StringComparison.Ordinal))
            return $"{nameof(Input)}.{nameof(Input.NewPassword)}";
        return string.Empty;
    }
}

public class ResetPasswordInput
{
    [Required, Sensitive]
    public string Ticket { get; set; } = string.Empty;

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
