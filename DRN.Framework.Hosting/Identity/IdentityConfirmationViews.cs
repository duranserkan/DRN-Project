using DRN.Framework.Hosting.Areas.Identity.Pages;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal sealed class IdentityConfirmationViews(IPageUtils pages, LinkGenerator links, IOptions<IdentityConfirmationOptions> options,
    ResendRegistrationEmail? resend = null)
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

    internal async Task<IResult> BrowserResultAsync(HttpContext context, bool confirmed, bool changingEmail)
    {
        if (confirmed && options.Value.SuccessRedirectUrl is { } destination)
        {
            SetConfirmationHeaders(context);
            return TypedResults.LocalRedirect(context.Request.ApplicationUrl(destination));
        }

        var status = confirmed ? StatusCodes.Status200OK : StatusCodes.Status401Unauthorized;
        var page = await RenderAsync(context, status, changingEmail);
        return Results.Content(page.Content, page.ContentType, statusCode: status);
    }

    internal async Task<ContentResult> RenderAsync(HttpContext context, int status, bool changingEmail)
    {
        var confirmed = status == StatusCodes.Status200OK;
        var model = new ConfirmationResultModel
        {
            Confirmed = confirmed,
            IsAddressChange = changingEmail,
            ResendUrl = !confirmed && !changingEmail ? GetResendUrl(context) : null
        };
        var html = await pages.RenderPageAsync("/Areas/Identity/Pages/ConfirmationResult.cshtml", model, context);
        SetConfirmationHeaders(context);
        return new ContentResult { Content = html, ContentType = "text/html; charset=utf-8", StatusCode = status };
    }

    private string? GetResendUrl(HttpContext context)
    {
        if (options.Value.ResendUrl is { } destination)
            return context.Request.ApplicationUrl(destination);
        return resend == null ? null : links.GetPathByPage(context, "/ResendConfirmationEmail", values: new { area = "Identity" });
    }

    private static void SetConfirmationHeaders(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
    }
}
