using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using DRN.Framework.SharedKernel;
using DRN.Framework.Utils.Extensions;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Logging.Diagnostics;
using DRN.Framework.Utils.Scope;
using Flurl.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Middlewares;

//https://learn.microsoft.com/en-us/aspnet/core/fundamentals/middleware/write
//https://learn.microsoft.com/en-us/aspnet/core/fundamentals/logging/
//https://github.com/serilog/serilog/wiki/Structured-Data
//todo: Model Capture in OnActionExecuting for auditing and observability purposes
public class HttpScopeMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IScopedLog scopedLog, IScopedUser scopedUser, IServiceProvider serviceProvider,
        ILogger<HttpScopeMiddleware> logger, IAppSettings appSettings, IDrnExceptionHandler exceptionHandler)
    {
        var responseHandled = false;
        var responseLogged = 0;
        var sanitizer = (scopedLog as ScopedLog)?.Sanitizer ?? DiagnosticSanitizer.FromSettings(appSettings);

        void LogResponse()
        {
            if (Interlocked.Exchange(ref responseLogged, 1) != 0)
                return;

            scopedLog.Add("Response_StatusCode", context.Response.StatusCode,
                exemptionReason: "HTTP response status, not a secret code.");
            scopedLog.Add("Response_ContentLength", context.Response.ContentLength ?? 0);
            logger.LogScoped(scopedLog);
        }

        try
        {
            context.Response.OnCompleted(() =>
            {
                LogResponse();
                return Task.CompletedTask;
            });
            RequestBufferingState.TryEnableBuffering(context, appSettings.Features);
            ResponseControls(context);
            PrepareScopeLog(context, scopedLog, sanitizer);
            context.Features.Set(scopedLog);
            ScopeContext.Initialize(context.TraceIdentifier, scopedLog, scopedUser, appSettings, serviceProvider);
            if (ExceptionPageAccessor.IsExceptionPage(context.Request.Path.Value))
            {
                context.Abort(); //Requesting exception pages are malicious. Exception pages are rendered when an exception occurs.
                return;
            }

            await next(context);
            responseHandled = true;
        }
        catch (Exception e)
        {
            if (context.Response.HasStarted)
            {
                scopedLog.AddException(e);
                scopedLog.Add("Response_Started", true);
                throw;
            }
            responseHandled = await HandleRequestExceptionAsync(context, e, scopedLog, appSettings, sanitizer, exceptionHandler);
        }
        finally
        {
            // Aborted or failed processing might not reach response completion.
            if (!responseHandled || context.RequestAborted.IsCancellationRequested)
                LogResponse();
        }
    }

    private static async Task<bool> HandleRequestExceptionAsync(HttpContext context, Exception exception, IScopedLog scopedLog,
        IAppSettings appSettings, IDiagnosticSanitizer sanitizer, IDrnExceptionHandler exceptionHandler)
    {
        context.Response.StatusCode = GetHttpStatusCode(exception);
        if (exception is FlurlHttpException flurlException)
            await flurlException.PrepareScopeLogForFlurlExceptionAsync(scopedLog, appSettings.Features, sanitizer, context.RequestAborted);

        scopedLog.AddException(exception);
        if (context.Response.StatusCode is < 100 or > 599)
        {
            context.Abort();
            return false;
        }

        if (context.Response.HasStarted)
            scopedLog.Add("Response_Started", true);

        await exceptionHandler.HandleExceptionAsync(context, exception);
        return true;
    }

    private static void ResponseControls(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            // Preserve the framework redirect policy before headers become read-only.
            if (context.Response.StatusCode == StatusCodes.Status302Found)
                context.Response.StatusCode = StatusCodes.Status303SeeOther;

            var headers = context.Response.Headers;
            if (headers.ContainsKey("Cache-Control"))
                return Task.CompletedTask;

            // Add headers to prevent caching
            headers.CacheControl = "no-store, no-cache, must-revalidate";
            headers.Pragma = "no-cache";
            headers.Expires = "0";

            return Task.CompletedTask;
        });
    }

    private static int GetHttpStatusCode(Exception e)
    {
        return e switch
        {
            DrnException dEx => dEx.Status,
            FlurlHttpException fEx => fEx.GetGatewayStatusCode(),
            BadHttpRequestException bEx => bEx.StatusCode,
            _ => 500
        };
    }

    internal static string GetDiagnosticUrl(HttpRequest request, IDiagnosticSanitizer sanitizer)
    {
        var path = request.PathBase.Add(request.Path).Value ?? "";
        return sanitizer.SanitizeUrl(request.HttpContext.GetEndpoint() is RouteEndpoint ? path + request.QueryString.Value : path);
    }

    internal static Task CaptureRoutedQueryAsync(HttpContext context, RequestDelegate next)
    {
        if (context.Request.QueryString.HasValue && context.GetEndpoint() is RouteEndpoint endpoint &&
            endpoint.Metadata.GetMetadata<LogQueryParamsAttribute>() is { Names.Count: > 0 } policy)
        {
            var log = ScopeContext.Log;
            var sanitizer = (log as ScopedLog)?.Sanitizer ?? DiagnosticSanitizer.FromSettings(ScopeContext.Settings);
            var selected = QueryString.Create(context.Request.Query.Where(pair => policy.Names.Contains(pair.Key)));
            var safeUrl = sanitizer.SanitizeUrl(selected.Value);
            var queryStart = safeUrl.IndexOf('?');
            if (queryStart >= 0)
                log.AddIfNotNullOrEmpty("Request_QueryString", safeUrl[(queryStart + 1)..]);
        }

        return next(context);
    }

    private static void PrepareScopeLog(HttpContext httpContext, IScopedLog scopedLog, IDiagnosticSanitizer sanitizer)
    {
        var request = httpContext.Request;
        // DiagnosticNameExemption: Request_IpAddress | Retain the request peer address in private operational diagnostics.
        scopedLog
        .WithLoggerName(nameof(HttpScopeMiddleware))
        .WithTraceIdentifier(httpContext.TraceIdentifier)
        .Add("Request_ContentLength", httpContext.Request.ContentLength ?? 0)
        .Add("HttpProtocol", httpContext.Request.Protocol.Split('/')[^1])
        .Add("HttpMethod", httpContext.Request.Method)
        .Add("HttpScheme", httpContext.Request.Scheme)
        .Add("Request_Host", sanitizer.SanitizeText(httpContext.Request.Host.ToString()))
        .Add("Request_Path", sanitizer.SanitizeUrl(request.PathBase.Add(request.Path).Value ?? ""))
        .Add("Request_IpAddress", httpContext.Connection.RemoteIpAddress?.ToString() ?? string.Empty);

        // DiagnosticNameExemption: Request_l5d-client-id | Retain the service mesh client identity in private operational diagnostics.
        scopedLog.AddIfNotNullOrEmpty("Request_l5d-client-id", httpContext.Request.Headers["l5d-client-id"].ToString());
    }
}
