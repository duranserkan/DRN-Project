using DRN.Framework.Hosting.Endpoints;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Options;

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
            _ => await pageUtils.RenderPageAsync<ServerErrorPageModel>(pagePath, model =>
            {
                model.Response.StatusCode = statusCode;
                model.RequestId = context.TraceIdentifier;
                model.OnInitialize();
            }, context)
        };
        context.Response.ContentLength = null;
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store, no-cache";
        await context.Response.WriteAsync(html, context.RequestAborted);
    }
}
