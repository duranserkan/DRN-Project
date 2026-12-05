using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace DRN.Framework.Hosting.Areas.Identity.Pages;

[AllowAnonymous]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class ResendConfirmationEmailModel(ResendRegistrationEmail? resend = null) : PageModel
{
    [BindProperty, FromForm, Personal]
    [Display(Name = "Email address")]
    [Required(ErrorMessage = "Enter your email address.")]
    [EmailAddress(ErrorMessage = "Enter a valid email address.")]
    public string Email { get; set; } = string.Empty;

    [TempData] public bool ResendRequested { get; set; }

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
