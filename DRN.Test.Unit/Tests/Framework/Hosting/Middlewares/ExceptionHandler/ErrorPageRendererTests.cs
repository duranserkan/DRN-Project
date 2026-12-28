using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Middlewares.ExceptionHandler;

public class ErrorPageRendererTests
{
    [Theory]
    [DataInlineUnit(500)]
    [DataInlineUnit(503)]
    [DataInlineUnit(599)]
    public async Task Server_Error_Page_Should_Use_Configured_Page_And_Preserve_Status(int status)
    {
        var pageUtils = Substitute.For<IPageUtils>();
        var options = Options.Create(new DrnPageOptions { ServerErrorPage = "/Errors/Server" });
        var renderer = new ErrorPageRenderer(pageUtils, options);
        await using var body = new MemoryStream();
        var context = new DefaultHttpContext
        {
            TraceIdentifier = "error-reference",
            Response = { Body = body, StatusCode = status }
        };
        pageUtils.RenderPageAsync("/Pages/Errors/Server.cshtml",
            Arg.Is<Action<ServerErrorPageModel>>(configure => MatchesServerError(configure, status)), context)
            .Returns("<h1>Configured error page</h1>");

        await renderer.WriteErrorAsync(context);

        context.Response.StatusCode.Should().Be(status);
        context.Response.Headers.Location.ToString().Should().BeEmpty();
        context.Response.ContentType.Should().Be("text/html; charset=utf-8");
        body.Position = 0;
        using var reader = new StreamReader(body);
        (await reader.ReadToEndAsync()).Should().Be("<h1>Configured error page</h1>");
        await pageUtils.Received(1).RenderPageAsync("/Pages/Errors/Server.cshtml",
            Arg.Is<Action<ServerErrorPageModel>>(configure => MatchesServerError(configure, status)), context);
    }

    [Theory]
    [DataInlineUnit("text/html", false, true)]
    [DataInlineUnit("text/html;q=0", false, false)]
    [DataInlineUnit("application/json", false, false)]
    [DataInlineUnit("*/*", false, false)]
    [DataInlineUnit("text/html", true, false)]
    public void Html_Error_Pages_Should_Require_Html_Accept_And_Exclude_Api_Endpoints(
        string accept, bool api, bool expected)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Accept = accept;
        if (api)
            context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new ApiControllerAttribute()), "API"));

        ErrorPageRenderer.WantsHtml(context).Should().Be(expected);
    }

    [Theory]
    [DataInlineUnit(null, 500, false)]
    [DataInlineUnit("/Errors/Server", 403, false)]
    [DataInlineUnit("/Errors/Server", 500, true)]
    [DataInlineUnit("/Errors/Server", 503, true)]
    [DataInlineUnit("/Errors/Server", 599, true)]
    [DataInlineUnit("/Errors/Server", 600, false)]
    public void Rendering_Should_Be_Opt_In_And_Only_For_Server_Errors(string? page, int status, bool expected)
    {
        var renderer = new ErrorPageRenderer(Substitute.For<IPageUtils>(),
            Options.Create(new DrnPageOptions { ServerErrorPage = page }));
        var context = new DefaultHttpContext();
        context.Response.StatusCode = status;
        context.Request.Headers.Accept = "text/html";

        renderer.CanRender(context).Should().Be(expected);
    }

    [Theory]
    [DataInlineUnit(400, null, "text/html", false, false)]
    [DataInlineUnit(400, "/Errors/BadRequest", "text/html", false, true)]
    [DataInlineUnit(400, "/Errors/BadRequest", "application/json", false, false)]
    [DataInlineUnit(400, "/Errors/BadRequest", "text/html", true, false)]
    [DataInlineUnit(404, null, "text/html", false, false)]
    [DataInlineUnit(404, "/Errors/Missing", "text/html", false, true)]
    [DataInlineUnit(404, "/Errors/Missing", "application/json", false, false)]
    [DataInlineUnit(404, "/Errors/Missing", "text/html", true, false)]
    [DataInlineUnit(429, null, "text/html", false, false)]
    [DataInlineUnit(429, "/Errors/Throttled", "text/html", false, true)]
    [DataInlineUnit(429, "/Errors/Throttled", "application/json", false, false)]
    [DataInlineUnit(429, "/Errors/Throttled", "text/html", true, false)]
    public void Client_Error_Rendering_Should_Be_Opt_In_And_Exclude_Api_Requests(
        int status, string? page, string accept, bool api, bool expected)
    {
        var renderer = new ErrorPageRenderer(Substitute.For<IPageUtils>(),
            Options.Create(new DrnPageOptions
            {
                BadRequestPage = status == 400 ? page : null,
                NotFoundPage = status == 404 ? page : null,
                TooManyRequestsPage = status == 429 ? page : null
            }));
        var context = new DefaultHttpContext();
        context.Response.StatusCode = status;
        context.Request.Headers.Accept = accept;
        if (api)
            context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new ApiControllerAttribute()), "API"));

        renderer.CanRender(context).Should().Be(expected);
    }

    [Fact]
    public async Task Bad_Request_Rendering_Should_Use_Configured_Page_Preserve_400_And_Invoke_OnInitialize()
    {
        var pageUtils = Substitute.For<IPageUtils>();
        var renderer = new ErrorPageRenderer(pageUtils,
            Options.Create(new DrnPageOptions { BadRequestPage = "/Errors/BadRequest" }));
        await using var body = new MemoryStream();
        var context = new DefaultHttpContext
        {
            TraceIdentifier = "bad-request-reference",
            Response = { Body = body, StatusCode = StatusCodes.Status400BadRequest }
        };
        pageUtils.RenderPageAsync("/Pages/Errors/BadRequest.cshtml",
                Arg.Is<Action<BadRequestPageModel>>(configure => MatchesBadRequest(configure)), context)
            .Returns("<h1>Bad request page</h1>");

        await renderer.WriteErrorAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        context.Response.Headers.Location.ToString().Should().BeEmpty();
        context.Response.Headers.CacheControl.ToString().Should().Contain("no-store");
        body.Position = 0;
        using var reader = new StreamReader(body);
        (await reader.ReadToEndAsync()).Should().Be("<h1>Bad request page</h1>");
    }

    [Fact]
    public async Task Not_Found_Rendering_Should_Use_Configured_Page_And_Preserve_404()
    {
        var pageUtils = Substitute.For<IPageUtils>();
        var renderer = new ErrorPageRenderer(pageUtils,
            Options.Create(new DrnPageOptions { NotFoundPage = "/Errors/Missing" }));
        await using var body = new MemoryStream();
        var context = new DefaultHttpContext
        {
            TraceIdentifier = "not-found-reference",
            Response = { Body = body, StatusCode = StatusCodes.Status404NotFound }
        };
        CspFor.Use(context, "Reports");
        pageUtils.RenderPageAsync("/Pages/Errors/Missing.cshtml",
                Arg.Is<Action<NotFoundPageModel>>(configure => MatchesNotFound(configure)), context)
            .Returns("<h1>Missing page</h1>");

        await renderer.WriteErrorAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status404NotFound);
        context.Items.Should().NotContainKey(CspFor.CspPolicyName);
        context.Response.Headers.Location.ToString().Should().BeEmpty();
        context.Response.Headers.CacheControl.ToString().Should().Contain("no-store");
        body.Position = 0;
        using var reader = new StreamReader(body);
        (await reader.ReadToEndAsync()).Should().Be("<h1>Missing page</h1>");
    }

    [Theory]
    [DataInlineUnit(" 42 ", 42, "/User/Login", "/gateway", "/User/Login", "/User/Login", "/gateway/User/Login")]
    [DataInlineUnit("0", null, "/User/Login", "", "/User/Login", "/User/Login", "/User/Login")]
    [DataInlineUnit("not-a-number", null, "/User/Login", "", "/User/Login", "/User/Login", "/User/Login")]
    [DataInlineUnit(null, null, "/Errors/Throttled", "/gateway", "/Errors/Throttled", null, null)]
    [DataInlineUnit("15", 15, null, "/gateway", "/unmatched", null, null)]
    public async Task TooManyRequests_Rendering_Should_Populate_Metadata_And_Omit_Self_Or_Unmatched_ReturnPath(
        string? retryAfter, int? expectedSeconds, string? viewEnginePath, string pathBase, string requestPath,
        string? expectedSourcePage, string? expectedReturnPath)
    {
        var pageUtils = Substitute.For<IPageUtils>();
        var renderer = new ErrorPageRenderer(pageUtils,
            Options.Create(new DrnPageOptions { TooManyRequestsPage = "/Errors/Throttled" }));
        await using var body = new MemoryStream();
        var context = new DefaultHttpContext
        {
            TraceIdentifier = "throttled-reference",
            Request = { PathBase = pathBase, Path = requestPath, QueryString = new QueryString("?handler=Verify&secret=probe") },
            Response = { Body = body, StatusCode = StatusCodes.Status429TooManyRequests }
        };
        if (retryAfter != null)
            context.Response.Headers.RetryAfter = retryAfter;
        if (viewEnginePath != null)
            context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(
                new PageActionDescriptor { ViewEnginePath = viewEnginePath, RelativePath = $"/Pages{viewEnginePath}.cshtml" }), "Page"));

        ProbeTooManyRequestsPageModel? observed = null;
        pageUtils.RenderPageAsync("/Pages/Errors/Throttled.cshtml",
                Arg.Do<Action<TooManyRequestsPageModel>>(configure =>
                {
                    observed = Apply(configure, new ProbeTooManyRequestsPageModel
                    {
                        PageContext = new() { HttpContext = new DefaultHttpContext() }
                    });
                }), context)
            .Returns("<h1>Too many attempts</h1>");

        await renderer.WriteErrorAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        context.Response.Headers.CacheControl.ToString().Should().Contain("no-store");
        if (retryAfter != null)
            context.Response.Headers.RetryAfter.ToString().Should().Be(retryAfter);
        observed.Should().NotBeNull();
        observed!.Initialized.Should().BeTrue();
        observed.RequestId.Should().Be("throttled-reference");
        observed.RetryAfterSeconds.Should().Be(expectedSeconds);
        observed.SourcePage.Should().Be(expectedSourcePage);
        observed.ReturnPath.Should().Be(expectedReturnPath);
        body.Position = 0;
        using var reader = new StreamReader(body);
        (await reader.ReadToEndAsync()).Should().Be("<h1>Too many attempts</h1>");
    }

    [Fact]
    public void Error_Page_Models_OnGet_Should_Set_Status_RequestId_And_Invoke_OnInitialize()
    {
        var badRequest = new ProbeBadRequestPageModel { PageContext = new() { HttpContext = new DefaultHttpContext { TraceIdentifier = "req-400" } } };
        badRequest.OnGet();
        badRequest.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        badRequest.RequestId.Should().Be("req-400");
        badRequest.Initialized.Should().BeTrue();

        var notFound = new ProbeNotFoundPageModel { PageContext = new() { HttpContext = new DefaultHttpContext { TraceIdentifier = "req-404" } } };
        notFound.OnGet();
        notFound.Response.StatusCode.Should().Be(StatusCodes.Status404NotFound);
        notFound.RequestId.Should().Be("req-404");
        notFound.Initialized.Should().BeTrue();

        var tooManyRequests = new ProbeTooManyRequestsPageModel { PageContext = new() { HttpContext = new DefaultHttpContext { TraceIdentifier = "req-429" } } };
        tooManyRequests.OnGet();
        tooManyRequests.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        tooManyRequests.RequestId.Should().Be("req-429");
        tooManyRequests.RetryAfterSeconds.Should().BeNull();
        tooManyRequests.ReturnPath.Should().BeNull();
        tooManyRequests.SourcePage.Should().BeNull();
        tooManyRequests.Initialized.Should().BeTrue();

        var serverError = new ProbeServerErrorPageModel { PageContext = new() { HttpContext = new DefaultHttpContext { TraceIdentifier = "req-500" } } };
        serverError.OnGet();
        serverError.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        serverError.RequestId.Should().Be("req-500");
        serverError.Initialized.Should().BeTrue();
    }

    private static bool MatchesServerError(Action<ServerErrorPageModel> configure, int status)
    {
        var model = Apply(configure, new ProbeServerErrorPageModel
        {
            PageContext = new() { HttpContext = new DefaultHttpContext() }
        });
        return model.RequestId == "error-reference" && model.Initialized && model.ObservedStatus == status;
    }

    private static bool MatchesBadRequest(Action<BadRequestPageModel> configure)
    {
        var model = Apply(configure, new ProbeBadRequestPageModel
        {
            PageContext = new() { HttpContext = new DefaultHttpContext() }
        });
        return model.RequestId == "bad-request-reference" && model.Initialized &&
               model.Response.StatusCode == StatusCodes.Status400BadRequest;
    }

    private static bool MatchesNotFound(Action<NotFoundPageModel> configure)
    {
        var model = Apply(configure, new ProbeNotFoundPageModel
        {
            PageContext = new() { HttpContext = new DefaultHttpContext() }
        });
        return model.RequestId == "not-found-reference" && model.Initialized &&
               model.Response.StatusCode == StatusCodes.Status404NotFound;
    }

    private static TModel Apply<TBase, TModel>(Action<TBase> configure, TModel model) where TModel : TBase
    {
        configure(model);
        return model;
    }

    private sealed class ProbeBadRequestPageModel : BadRequestPageModel
    {
        public bool Initialized { get; private set; }
        protected internal override void OnInitialize() => Initialized = true;
    }

    private sealed class ProbeNotFoundPageModel : NotFoundPageModel
    {
        public bool Initialized { get; private set; }
        protected internal override void OnInitialize() => Initialized = true;
    }

    private sealed class ProbeTooManyRequestsPageModel : TooManyRequestsPageModel
    {
        public bool Initialized { get; private set; }
        protected internal override void OnInitialize() => Initialized = true;
    }

    private sealed class ProbeServerErrorPageModel : ServerErrorPageModel
    {
        public bool Initialized { get; private set; }
        public int ObservedStatus { get; private set; }

        protected internal override void OnInitialize()
        {
            Initialized = true;
            ObservedStatus = Response.StatusCode;
        }
    }
}
