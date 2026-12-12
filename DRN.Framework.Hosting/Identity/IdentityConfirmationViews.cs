using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal sealed class IdentityConfirmationViews(IOptions<IdentityConfirmationOptions> confirmationOptions)
{
    private bool HasBrowserResponse =>
        confirmationOptions.Value.ResultPage != null ||
        confirmationOptions.Value.SuccessRedirectUrl != null ||
        confirmationOptions.Value.FailureRedirectUrl != null;

    internal static IdentityConfirmationViews? ForBrowser(HttpContext context)
    {
        var views = context.RequestServices.GetService<IdentityConfirmationViews>();
        if (views is not { HasBrowserResponse: true })
            return null;

        var accepted = context.Request.GetTypedHeaders().Accept?
            .Where(media => media.Quality.GetValueOrDefault(1) > 0)
            .ToArray();
        if (accepted is not { Length: > 0 })
            return null;

        var maxQuality = accepted.Max(media => media.Quality.GetValueOrDefault(1));
        return accepted.Any(media =>
            media.Quality.GetValueOrDefault(1) >= maxQuality &&
            media.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase))
            ? views
            : null;
    }

    internal async Task<IResult?> BrowserResultAsync(HttpContext context, bool confirmed, bool changingEmail)
    {
        var options = confirmationOptions.Value;
        if (confirmed && options.SuccessRedirectUrl is { } successDestination)
        {
            SetConfirmationHeaders(context);
            return TypedResults.LocalRedirect(context.Request.ApplicationUrl(successDestination));
        }

        if (!confirmed && options.FailureRedirectUrl is { } failureDestination)
        {
            SetConfirmationHeaders(context);
            return TypedResults.LocalRedirect(context.Request.ApplicationUrl(failureDestination));
        }

        if (options.ResultPage == null)
            return null;

        var status = confirmed ? StatusCodes.Status200OK : StatusCodes.Status401Unauthorized;
        var page = await RenderAsync(context, status, changingEmail);
        return page == null ? null : Results.Content(page.Content, page.ContentType, statusCode: status);
    }

    internal async Task<IActionResult?> RenderFailureResultAsync(HttpContext context, int status, bool changingEmail)
    {
        if (confirmationOptions.Value.FailureRedirectUrl is { } failureDestination)
        {
            SetConfirmationHeaders(context);
            return new LocalRedirectResult(context.Request.ApplicationUrl(failureDestination));
        }

        return await RenderAsync(context, status, changingEmail);
    }

    internal async Task<ContentResult?> RenderAsync(HttpContext context, int status, bool changingEmail)
    {
        if (confirmationOptions.Value.ResultPage is not { } pageName)
            return null;

        var confirmed = status == StatusCodes.Status200OK;
        var pages = context.RequestServices.GetRequiredService<IPageUtils>();
        var html = await pages.RenderPageAsync<ConfirmationResultModel>($"/Pages{pageName}.cshtml", model =>
        {
            model.Confirmed = confirmed;
            model.IsAddressChange = changingEmail;
        }, context);
        SetConfirmationHeaders(context);
        return new ContentResult { Content = html, ContentType = "text/html; charset=utf-8", StatusCode = status };
    }

    internal static void SetConfirmationHeaders(HttpContext context)
    {
        if (context.Response.HasStarted)
            return;

        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
    }
}
