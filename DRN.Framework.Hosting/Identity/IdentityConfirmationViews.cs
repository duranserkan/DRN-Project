using DRN.Framework.Hosting.Areas.Identity.Pages;
using DRN.Framework.Hosting.Endpoints;
using Microsoft.AspNetCore.Mvc;

namespace DRN.Framework.Hosting.Identity;

internal sealed class IdentityConfirmationViews(IPageUtils pages)
{
    internal static IdentityConfirmationViews? ForBrowser(HttpContext context)
    {
        var preferred = context.Request.GetTypedHeaders().Accept?
            .Where(media => media.Quality.GetValueOrDefault(1) > 0)
            .OrderByDescending(media => media.Quality.GetValueOrDefault(1))
            .FirstOrDefault();
        return preferred?.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) == true
            ? context.RequestServices.GetService<IdentityConfirmationViews>()
            : null;
    }

    internal async Task<ContentResult> RenderAsync(HttpContext context, int status, bool changingEmail)
    {
        var model = new ConfirmationResultModel { Confirmed = status == StatusCodes.Status200OK, IsAddressChange = changingEmail };
        var html = await pages.RenderPageAsync("/Areas/Identity/Pages/ConfirmationResult.cshtml", model, context);
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        return new ContentResult { Content = html, ContentType = "text/html; charset=utf-8", StatusCode = status };
    }
}
