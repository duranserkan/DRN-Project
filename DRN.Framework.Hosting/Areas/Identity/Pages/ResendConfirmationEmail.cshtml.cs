using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Identity;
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
    [StringLength(RegistrationEmailQueue.MaxEmailLength)]
    [EmailAddress(ErrorMessage = "Enter a valid email address.")]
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

        await resend(HttpContext, Email);
        ResendRequested = true;
        return RedirectToPage();
    }
}
