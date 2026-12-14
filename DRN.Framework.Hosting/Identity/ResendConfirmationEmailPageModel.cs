using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace DRN.Framework.Hosting.Identity;

/// <summary>
/// Reusable Razor Page model for resending email confirmation instructions.
/// Derive from this class in the consuming application and supply <see cref="ConfirmationEndpoint"/>.
/// </summary>
[AllowAnonymous]
[IdentityRequest]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public abstract class ResendConfirmationEmailPageModel<TUser> : PageModel where TUser : class
{
    [Sensitive(false, Justification = "Email confirmation endpoint descriptor.")]
    protected abstract ApiEndpoint ConfirmationEndpoint { get; }

    /// <summary>Optional Razor page name for the Post-Redirect-Get redirect after queuing. Null redirects to the current page.</summary>
    protected virtual string? RedirectPageName => null;

    [BindProperty, FromForm, Personal, PersonalData]
    [Display(Name = "Email address")]
    [Required(ErrorMessage = "Enter your email address.")]
    [StringLength(IdentityApiHelper.MaxEmailLength)]
    [IdentityEmailAddress]
    public string Email { get; set; } = string.Empty;

    [TempData]
    public bool ResendRequested { get; set; }

    public virtual IActionResult OnPost()
    {
        if (!ModelState.IsValid)
            return Page();

        var admission = IdentityEmailDelivery.QueueRegistrationInstructions<TUser>(HttpContext, Email, ConfirmationEndpoint);
        if (admission == IdentityEmailAdmission.InvalidEmail)
        {
            ModelState.AddModelError(nameof(Email), "Enter a valid email address.");
            return Page();
        }

        if (admission == IdentityEmailAdmission.QueueUnavailable)
        {
            ScopeContext.Problem.Detail = "We couldn't queue the confirmation email. Please try again later.";
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        ResendRequested = true;
        return RedirectPageName is { } pageName ? RedirectToPage(pageName) : RedirectToPage();
    }
}
