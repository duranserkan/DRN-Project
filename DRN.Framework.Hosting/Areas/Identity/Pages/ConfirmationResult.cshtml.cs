using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace DRN.Framework.Hosting.Areas.Identity.Pages;

[AllowAnonymous]
[ConfirmationPageAccess]
public class ConfirmationResultModel : PageModel
{
    public bool Confirmed { get; init; }
    public bool IsAddressChange { get; init; }
    public string? ResendUrl { get; init; }

    // Only the confirmation endpoint can supply a verified outcome.
    public IActionResult OnGet() => NotFound();
}
