using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler.Utils;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Test.Utils.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;

namespace DRN.Test.Integration.Tests.Framework.Hosting.ExceptionHandler;

public class IdentityRequestCaptureTests
{
    [Theory]
    [DataInline(true, true)]
    [DataInline(true, false)]
    [DataInline(false, true)]
    [DataInline(false, false)]
    public async Task Request_Capture_Should_Protect_Forms_Before_Routing_And_Sensitive_Endpoints_After_Routing(
        DrnTestContext context, bool sensitive, bool form)
    {
        const string path = "/capture";
        var application = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<ForwardedHeadersTestProgram>();
        var metadata = sensitive ? new EndpointMetadataCollection(new IdentityRequestAttribute()) : EndpointMetadataCollection.Empty;
        var route = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse(path), 0, metadata, "Capture");
        using var scope = application.Services.CreateScope();
        using var body = new MemoryStream(form ? "field=fixture"u8.ToArray() : "fixture"u8.ToArray());
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider, RequestAborted = TestContext.Current.CancellationToken };
        if (!form) http.SetEndpoint(route);
        http.Request.Path = path;
        http.Request.QueryString = new QueryString("?page=1");
        http.Request.Method = HttpMethods.Post;
        http.Request.ContentType = form ? "application/x-www-form-urlencoded" : "text/plain";
        http.Request.ContentLength = body.Length;
        http.Request.Body = body;
        var settings = application.Services.GetRequiredService<IAppSettings>();
        RequestBufferingState.TryEnableBuffering(http, settings.Features).IsBuffered.Should().Be(!form && !sensitive);
        if (form)
        {
            (await RequestBufferingState.ReadBodyAsync(http, http.RequestAborted)).Should().Be("[Request body omitted]");
            http.SetEndpoint(route);
        }

        var model = await scope.ServiceProvider.GetRequiredService<IExceptionUtils>().CreateErrorPageModelAsync(http, new InvalidOperationException("failure"));
        model.RequestPath.Should().Be(http.Request.Path.Value);
        if (form) model.RequestBody.Should().NotContain("fixture");
        else model.RequestBody.Should().Be(sensitive ? "[Request body omitted]" : "fixture");
        model.Query.QueryString.Should().Be(sensitive ? string.Empty : "?page=1");
        if (sensitive) model.Query.Queries.Should().BeEmpty();
    }
}
