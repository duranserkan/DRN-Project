using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace DRN.Framework.Hosting.Identity;

[AttributeUsage(AttributeTargets.Class)]
internal sealed class ConfirmationResultPageAccessAttribute : Attribute, IAuthorizationFilter, IOrderedFilter
{
    // Reject direct requests before Razor Pages validates antiforgery tokens.
    public int Order => 0;

    public void OnAuthorization(AuthorizationFilterContext context) =>
        context.Result = new NotFoundResult();
}

[AllowAnonymous]
[ConfirmationResultPageAccess]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public class ConfirmationResultModel : PageModel
{
    public bool Confirmed { get; set; }
    public bool IsAddressChange { get; set; }

    // Only the confirmation endpoint can supply a verified outcome.
    public IActionResult OnGet() => NotFound();
}
