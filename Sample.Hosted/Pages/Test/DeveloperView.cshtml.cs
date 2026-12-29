using DRN.Framework.Hosting.Areas.Developer.Pages;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler.Utils;

namespace Sample.Hosted.Pages.Test;

[DeveloperExceptionPreview]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class DeveloperView(IExceptionUtils exceptionUtils, IPageUtils pageUtils, ApplicationStartupReportProvider startup) : PageModel
{
    public async Task<IActionResult> OnGetAsync()
    {
        try
        {
            // Throw the preview exception to capture stack frames for the diagnostics page.
            throw new InvalidOperationException("Developer diagnostics preview.");
        }
        catch (InvalidOperationException exception)
        {
            var page = new RuntimeExceptionPage
            {
                ErrorModel = await exceptionUtils.CreateErrorPageModelAsync(HttpContext, exception),
                Startup = startup
            };
            var html = await pageUtils.RenderPageAsync(ExceptionPageAccessor.RuntimeExceptionPagePath, page, HttpContext);
            return Content(html, "text/html; charset=utf-8");
        }
    }
}
