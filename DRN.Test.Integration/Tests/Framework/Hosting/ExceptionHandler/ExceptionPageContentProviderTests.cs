using DRN.Framework.Hosting.Areas.Developer.Pages;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler.Utils;
using DRN.Test.Utils.Hosting;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;

namespace DRN.Test.Integration.Tests.Framework.Hosting.ExceptionHandler;

public class ExceptionPageContentProviderTests
{
    [Theory]
    [DataInline("", false)]
    [DataInline("/gateway", false)]
    [DataInline("", true)]
    [DataInline("/gateway", true)]
    public async Task Error_Pages_Should_Render_Assets_With_The_Parent_PathBase_And_Nonce(
        DrnTestContext context, string pathBase, bool compilation)
    {
        var application = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<ForwardedHeadersTestProgram>();
        using var scope = application.Services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.PathBase = pathBase;
        http.Request.Path = "/failing-page";
        http.Items["NETESCAPADES_NONCE"] = "error-page-test-nonce";
        Exception exception = compilation ? new TestCompilationException() : new InvalidOperationException("Test failure");
        var model = await scope.ServiceProvider.GetRequiredService<IExceptionUtils>().CreateErrorPageModelAsync(http, exception);

        var result = await scope.ServiceProvider.GetRequiredService<IExceptionPageContentProvider>()
            .CreateErrorContentResult(http, exception, model);

        result.ContentType.Should().Be("text/html; charset=utf-8");
        result.Content.Should().NotContain("startuppage").And.NotContain("CaptureRoutedQueryAsync")
            .And.NotContain("Frontend dependencies");
        var label = compilation ? "Show compilation source" : "Show exception details";
        result.Content.Should().Contain("<details class=\"rawExceptionBlock\">").And.Contain($"<summary>{label}</summary>");
        result.Content.Should().Contain($"href=\"{pathBase}/_content/DRN.Framework.Hosting/css/error-page.css\"")
            .And.Contain($"href=\"{pathBase}/_content/DRN.Framework.Hosting/error-page-icon.svg\"")
            .And.Contain($"src=\"{pathBase}/_content/DRN.Framework.Hosting/js/error-page.js\"")
            .And.Contain("Nonce=\"error-page-test-nonce\"")
            .And.NotContain("~/_content/");
        if (compilation)
            result.Content.Should().Contain("id=\"frame1\"").And.Contain("id=\"frame2\"")
                .And.Contain("class=\"expandCollapseButton\"").And.Contain("<ol start=\"4\" class=\"collapsible\" hidden>");
        else
        {
            result.Content.Should().Contain($"src=\"{pathBase}/_content/DRN.Framework.Hosting/jsoneditor/json-editor.js\"");
            result.Content.Should().MatchRegex(
                """<script\b(?=[^>]*\bid="exception-log-data")(?=[^>]*\btype="application/json")[^>]*\bNonce="error-page-test-nonce"[^>]*>""");
        }
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Startup_Preview_Should_Encode_Host_Data_And_Explain_Missing_Sections(DrnTestContext context, bool available)
    {
        var application = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<ForwardedHeadersTestProgram>();
        using var scope = application.Services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var provider = new ApplicationStartupReportProvider();
        if (available)
            provider.Report = new ApplicationStartupReport("Host<probe>", "Development", TimeSpan.Zero, true, false, [],
                new RequestPipelineSummary([], []) { StartupFiltersAvailable = false, MiddlewaresAvailable = false },
                new ApplicationDependencySummary(true, [new ApplicationDependency("<library>", "1&2", "project")]),
                new ApplicationEndpointSummary(false, [], [], []));
        var page = new RuntimeExceptionPage
        {
            Startup = provider,
            ErrorModel = await scope.ServiceProvider.GetRequiredService<IExceptionUtils>()
                .CreateErrorPageModelAsync(http, new InvalidOperationException("preview"))
        };

        var html = await scope.ServiceProvider.GetRequiredService<IPageUtils>()
            .RenderPageAsync(ExceptionPageAccessor.RuntimeExceptionPagePath, page, http);

        html.Should().Contain("id=\"startuppage\"");
        if (available)
            html.Should().Contain("Host&lt;probe&gt;").And.Contain("&lt;library&gt;").And.Contain("1&amp;2")
                .And.NotContain("<library>").And.Contain("Startup filters are unavailable.")
                .And.Contain("Middleware registrations are unavailable.").And.Contain("Validated routes and typed labels are unavailable.")
                .And.Contain("Projects (1)").And.Contain("Framework declarations are unavailable.")
                .And.Contain("Frontend dependencies are unavailable.");
        else
            html.Should().Contain("The startup report is unavailable for this host.");
    }

    private sealed class TestCompilationException : Exception, ICompilationException
    {
        private static readonly string[] SourceFiles = ["first.cshtml", "second.cshtml"];

        public IEnumerable<CompilationFailure> CompilationFailures => SourceFiles
            .Select(file => new CompilationFailure(file, string.Join(Environment.NewLine, "before", "line 2", "line 3", "after"),
                "generated source", [new DiagnosticMessage("error", "error", file, 2, 0, 3, 1)]));
    }
}
