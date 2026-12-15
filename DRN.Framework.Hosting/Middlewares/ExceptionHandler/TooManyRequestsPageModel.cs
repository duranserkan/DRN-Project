using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace DRN.Framework.Hosting.Middlewares.ExceptionHandler;

[AllowAnonymous]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public class TooManyRequestsPageModel : PageModel
{
    public string RequestId { get; set; } = string.Empty;
    public int? RetryAfterSeconds { get; set; }
    public string? ReturnPath { get; set; }
    public string? SourcePage { get; set; }

    public virtual void OnGet()
    {
        Response.StatusCode = StatusCodes.Status429TooManyRequests;
        RequestId = HttpContext.TraceIdentifier;
        OnInitialize();
    }

    protected internal virtual void OnInitialize() { }
}
