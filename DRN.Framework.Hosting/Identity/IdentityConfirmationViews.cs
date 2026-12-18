using System.Text.Encodings.Web;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Extensions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal sealed class IdentityConfirmationViews(IOptions<DrnPageOptions> pageOptions)
{
    private readonly ConfirmationPageOptions _confirmation = pageOptions.Value.Confirmation;

    private bool HasBrowserResponse =>
        _confirmation.ResultPage != null ||
        _confirmation.SuccessRedirectUrl != null ||
        _confirmation.FailureRedirectUrl != null;

    internal static IResult ConfirmationForm(HttpContext context, string action, string userId, string code, string? changedEmail)
    {
        var tokens = context.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(context);
        if (tokens.RequestToken == null) return TypedResults.BadRequest();
        var change = context.Request.Query.ContainsKey(nameof(changedEmail));
        var title = change ? "Confirm your new email address" : "Confirm your email address";
        var address = change ? Hidden(nameof(changedEmail), changedEmail ?? "") : "";
        var html = $"""
            <html lang="en"><head><meta charset="utf-8"/><meta name="viewport" content="width=device-width, initial-scale=1"/>
            <meta name="referrer" content="no-referrer"/><title>{title}</title></head>
            <body><main><h1>{title}</h1><p>Continue only if you requested this change. Otherwise, close this page.</p>
            <form method="post" action="{HtmlEncoder.Default.Encode(action)}">
            {Hidden(tokens.FormFieldName, tokens.RequestToken)}{Hidden(nameof(userId), userId)}{Hidden(nameof(code), code)}{address}
            <button type="submit">Confirm email address</button></form></main></body></html>
            """;
        return TypedResults.Content(html, "text/html; charset=utf-8");

        static string Hidden(string name, string value) =>
            $"<input type=\"hidden\" name=\"{HtmlEncoder.Default.Encode(name)}\" value=\"{HtmlEncoder.Default.Encode(value)}\"/>";
    }

    internal static IdentityConfirmationViews? ForBrowser(HttpContext context)
    {
        var views = context.RequestServices.GetService<IdentityConfirmationViews>();
        if (views is not { HasBrowserResponse: true })
            return null;
        if (context.GetEndpoint()?.Metadata.GetMetadata<PageActionDescriptor>() != null)
            return views;

        var accepted = context.Request.GetTypedHeaders().Accept;
        if (accepted is not { Count: > 0 })
            return null;

        var maxQuality = 0d;
        var htmlQuality = -1d;
        foreach (var media in accepted)
        {
            var quality = media.Quality.GetValueOrDefault(1);
            if (quality > maxQuality) maxQuality = quality;
            if (quality > htmlQuality && media.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase))
                htmlQuality = quality;
        }

        return maxQuality > 0 && htmlQuality >= maxQuality ? views : null;
    }

    internal async Task<IResult?> BrowserResultAsync(HttpContext context, bool confirmed, bool changingEmail)
    {
        var destination = confirmed ? _confirmation.SuccessRedirectUrl : _confirmation.FailureRedirectUrl;
        if (destination != null)
        {
            SetConfirmationHeaders(context);
            return TypedResults.LocalRedirect(context.Request.ApplicationUrl(destination));
        }

        var status = confirmed ? StatusCodes.Status200OK : StatusCodes.Status401Unauthorized;
        var page = await RenderAsync(context, status, changingEmail);
        return page == null ? null : Results.Content(page.Content, page.ContentType, statusCode: status);
    }

    internal async Task<IActionResult?> RenderResultAsync(HttpContext context, int status, bool changingEmail)
    {
        var destination = status == StatusCodes.Status200OK ? _confirmation.SuccessRedirectUrl : _confirmation.FailureRedirectUrl;
        if (destination != null)
        {
            SetConfirmationHeaders(context);
            return new LocalRedirectResult(context.Request.ApplicationUrl(destination));
        }

        return await RenderAsync(context, status, changingEmail);
    }

    internal async Task<ContentResult?> RenderAsync(HttpContext context, int status, bool changingEmail)
    {
        if (_confirmation.ResultPage is not { } pageName)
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
