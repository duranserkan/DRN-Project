using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace DRN.Framework.Hosting.Areas.Identity.Pages;

[AllowAnonymous]
[ConfirmationPageAccess(resendForm: true)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ResendConfirmationEmailModel(ResendRegistrationEmail? resend = null) : PageModel
{
    [BindProperty, FromForm, Personal]
    [Display(Name = "Email address")]
    [Required(ErrorMessage = "Enter your email address.")]
    [StringLength(IdentityApiHelper.MaxEmailLength)]
    [IdentityEmailAddress]
    public string Email { get; set; } = string.Empty;

    [TempData] public bool ResendRequested { get; set; }

    public IActionResult OnGet() => resend == null ? NotFound() : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        if (resend == null) return NotFound();
        if (!ModelState.IsValid) return Page();

        IdentityEmailAdmission admission;
        try { admission = await resend(HttpContext, Email); }
        catch (BadHttpRequestException ex) when (!Response.HasStarted && ex.StatusCode == StatusCodes.Status503ServiceUnavailable)
        {
            return StatusCode(ex.StatusCode);
        }
        if (Response.HasStarted || Response.StatusCode is >= 300 and < 400) return new EmptyResult();
        if (Response.StatusCode >= StatusCodes.Status400BadRequest) return StatusCode(Response.StatusCode);
        if (admission == IdentityEmailAdmission.QueueUnavailable) return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (admission == IdentityEmailAdmission.InvalidEmail) return BadRequest();
        ResendRequested = true;
        return RedirectToPage();
    }
}
