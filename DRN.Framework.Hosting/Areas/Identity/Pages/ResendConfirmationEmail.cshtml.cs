using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace DRN.Framework.Hosting.Areas.Identity.Pages;

[AllowAnonymous]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ResendConfirmationEmailModel(ResendRegistrationEmail? resend = null) : PageModel
{
    [BindProperty, FromForm, Personal]
    [Display(Name = "Email address")]
    [Required(ErrorMessage = "Enter your email address.")]
    [StringLength(IdentityApiHelper.MaxEmailLength)]
    [IdentityEmailAddress(ErrorMessage = "Enter a valid email address.")]
    public string Email { get; set; } = string.Empty;

    [TempData] public bool ResendRequested { get; set; }

    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        if (resend == null)
        {
            context.Result = NotFound();
            return;
        }

        if (context.HandlerMethod != null) return;

        Response.Headers.Allow = "GET, HEAD, POST";
        context.Result = StatusCode(StatusCodes.Status405MethodNotAllowed);
    }

    public IActionResult OnGet() => resend == null ? NotFound() : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        if (resend == null) return NotFound();
        if (!ModelState.IsValid) return Page();

        try { await resend(HttpContext, Email); }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status503ServiceUnavailable)
        {
            // A host-provided delegate may still use the original queue-full signal.
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        if (Response.StatusCode == StatusCodes.Status503ServiceUnavailable)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        ResendRequested = true;
        return RedirectToPage();
    }
}
