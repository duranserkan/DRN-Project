using System.Globalization;
using DRN.Framework.Hosting.DrnProgram.Configurators;
using DRN.Framework.Hosting.Endpoints;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace DRN.Framework.Hosting.Middlewares.ExceptionHandler;

[Transient<ErrorPageRenderer>]
public class ErrorPageRenderer(IPageUtils pageUtils, IOptions<DrnPageOptions> options)
{
    public bool CanRender(HttpContext context) =>
        GetPageName(context.Response.StatusCode) != null && WantsHtml(context);

    private string? GetPageName(int statusCode) => statusCode switch
    {
        StatusCodes.Status400BadRequest => options.Value.BadRequestPage,
        StatusCodes.Status404NotFound => options.Value.NotFoundPage,
        StatusCodes.Status429TooManyRequests => options.Value.TooManyRequestsPage,
        >= 500 and <= 599 => options.Value.ServerErrorPage,
        _ => null
    };

    public static bool WantsHtml(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<IApiBehaviorMetadata>() == null &&
        context.Request.GetTypedHeaders().Accept?.Any(value =>
            value.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) &&
            value.Quality.GetValueOrDefault(1) > 0) == true;

    public async Task WriteErrorAsync(HttpContext context)
    {
        var pageName = GetPageName(context.Response.StatusCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(pageName);
        var pagePath = $"/Pages{pageName}.cshtml";
        var statusCode = context.Response.StatusCode;
        var html = statusCode switch
        {
            StatusCodes.Status400BadRequest => await pageUtils.RenderPageAsync<BadRequestPageModel>(pagePath, model =>
            {
                model.Response.StatusCode = statusCode;
                model.RequestId = context.TraceIdentifier;
                model.OnInitialize();
            }, context),
            StatusCodes.Status404NotFound => await pageUtils.RenderPageAsync<NotFoundPageModel>(pagePath, model =>
            {
                model.Response.StatusCode = statusCode;
                model.RequestId = context.TraceIdentifier;
                model.OnInitialize();
            }, context),
            StatusCodes.Status429TooManyRequests => await pageUtils.RenderPageAsync<TooManyRequestsPageModel>(pagePath, model =>
            {
                model.Response.StatusCode = statusCode;
                model.RequestId = context.TraceIdentifier;
                model.RetryAfterSeconds = TryParseRetryAfterSeconds(context.Response.Headers.RetryAfter);
                if (context.GetEndpoint()?.Metadata.GetMetadata<PageActionDescriptor>() is { } page &&
                    !string.Equals(page.ViewEnginePath, pageName, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(page.RelativePath, pagePath, StringComparison.OrdinalIgnoreCase))
                {
                    model.SourcePage = page.ViewEnginePath;
                    var path = context.Request.PathBase.Add(context.Request.Path).ToUriComponent();
                    model.ReturnPath = DrnPageOptions.IsValidAppPage(path) ? path : null;
                }
                model.OnInitialize();
            }, context),
            _ => await pageUtils.RenderPageAsync<ServerErrorPageModel>(pagePath, model =>
            {
                model.Response.StatusCode = statusCode;
                model.RequestId = context.TraceIdentifier;
                model.OnInitialize();
            }, context)
        };
        DrnSecurityConfigurator.MarkReplacementHtml(context);
        context.Response.ContentLength = null;
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store, no-cache";
        await context.Response.WriteAsync(html, context.RequestAborted);
    }

    private static int? TryParseRetryAfterSeconds(StringValues retryAfter)
    {
        if (retryAfter.Count != 1)
            return null;

        var raw = retryAfter[0]?.Trim();
        return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? seconds
            : null;
    }
}
