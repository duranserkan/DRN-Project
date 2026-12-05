using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace DRN.Framework.Hosting.Areas.Identity.Pages;

[AllowAnonymous]
public class ConfirmationResultModel : PageModel
{
    public bool Confirmed { get; init; }
    public bool IsAddressChange { get; init; }
    public string? ResendUrl { get; init; }

    // Only the confirmation endpoint can supply a verified outcome.
    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context) => context.Result = NotFound();

    public IActionResult OnGet() => NotFound();
}
