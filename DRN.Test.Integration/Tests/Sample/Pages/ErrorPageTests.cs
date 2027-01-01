using System.Text.Json;
using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using DRN.Framework.Hosting.Utils.Vite;
using DRN.Framework.Utils.Scope;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace DRN.Test.Integration.Tests.Sample.Pages;

public class ErrorPageTests
{
    private readonly record struct ErrorPageCase(string Path, HttpStatusCode Status, string Heading);

    private const string SensitiveMessage = "private-error-probe-password";

    [Theory]
    [DataInline("Staging")]
    [DataInline("Production")]
    public void Sample_Environment_Should_Provide_A_Valid_Private_Seed(DrnTestContext context, string environment)
    {
        PageTestHelper.ConfigureSampleEnvironment(context, environment);
        var configuration = context.BuildConfigurationRoot();
        configuration["Environment"].Should().Be(environment);
        var seed = configuration["DrnAppFeatures:SeedKey"];
        new AppSecuritySettings(new DrnAppFeatures { SeedKey = seed! }).RequirePrivateSeed();
    }

    [Theory]
    [DataInline("Development")]
    [DataInline("Staging")]
    [DataInline("Production")]
    public async Task Razor_Validation_Should_Keep_The_Explicit_Result_Contract(DrnTestContext context, string environment)
    {
        var configureServices = PageTestHelper.ConfigureSampleEnvironment(context, environment);
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services =>
            {
                configureServices(services);
                services.Configure<MvcOptions>(options => options.Filters.Add(new ErrorProbeFilter()));
            }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new()
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });

        foreach (var htmx in new[] { false, true })
        {
            using var pageRequest = new HttpRequestMessage(HttpMethod.Get, "/?errorProbe=invalid-model");
            pageRequest.Headers.Accept.ParseAdd("application/problem+json");
            if (htmx) pageRequest.Headers.Add("HX-Request", "true");
            using var page = await client.SendAsync(pageRequest);
            page.StatusCode.Should().Be(HttpStatusCode.OK);
            page.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
            (await page.Content.ReadAsStringAsync()).Should().NotContain("\"errors\":");
        }

        client.DefaultRequestHeaders.Add("HX-Request", "true");
        using var validation = await client.GetAsync("/?errorProbe=validation-problem");
        using var problem = await ProblemDetailsAssertions.ReadProblemAsync(validation, 422);
        problem.RootElement.GetProperty("errors").GetProperty("Input.Name")[0].GetString().Should().Be("Enter a name.");
        problem.RootElement.GetProperty("errors").GetProperty(string.Empty)[0].GetString().Should().Be("Review the form.");
        problem.RootElement.GetProperty("requestId").GetString().Should().Be("error-page-test-reference");

        using var fragment = await client.GetAsync("/?errorProbe=validation-html");
        fragment.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        fragment.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        fragment.Headers.GetValues("X-DRN-Validation").Should().Equal("true");
        (await fragment.Content.ReadAsStringAsync()).Should().Be("<p>Review the form.</p>");
    }

    [Theory]
    [DataInline("Development", "")]
    [DataInline("Staging", "")]
    [DataInline("Staging", "/gateway")]
    [DataInline("Production", "")]
    [DataInline("Production", "/gateway")]
    public async Task Error_Pages_Should_Preserve_Status_And_Redact_Details(
        DrnTestContext context, string environment, string pathBase)
    {
        var configureServices = PageTestHelper.ConfigureSampleEnvironment(context, environment);
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services =>
            {
                configureServices(services);
                services.AddSingleton<IStartupFilter>(new PathBaseStartupFilter(pathBase));
                services.Configure<MvcOptions>(options => options.Filters.Add(new ErrorProbeFilter()));
            }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new()
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        var expectedHomePath = pathBase.Length == 0 ? "/" : pathBase;
        var bootstrap = application.Services.GetRequiredService<IViteManifest>()
            .GetManifestItem("buildwww/lib/bootstrap/bootstrap.scss");
        bootstrap.Should().NotBeNull();
        bootstrap.Path.Should().NotBeNullOrEmpty();
        var stylesheetPath = pathBase + bootstrap.BrowserPath;

        foreach (var (path, status, heading) in new ErrorPageCase[]
                 {
                     new("/BadRequest", HttpStatusCode.BadRequest, "Bad request"),
                     new("/AccessDenied", HttpStatusCode.Forbidden, "Access denied"),
                     new("/NotFound", HttpStatusCode.NotFound, "Page not found"),
                     new("/TooManyRequests", HttpStatusCode.TooManyRequests, "Too many attempts"),
                     new("/SomethingWentWrong", HttpStatusCode.InternalServerError, "Something went wrong")
                 })
        {
            using var response = await client.GetAsync(pathBase + path + "?ReturnUrl=https://untrusted.example/&message=" + SensitiveMessage);
            response.StatusCode.Should().Be(status);
            response.Headers.Location.Should().BeNull();
            response.Headers.CacheControl!.NoStore.Should().BeTrue();
            var html = await response.Content.ReadAsStringAsync();
            PageTestHelper.AssertPageHeading(html, heading);
            PageTestHelper.ReadLink(html, "Return home").Should().Be(expectedHomePath);
            html.Should().Contain($"href=\"{stylesheetPath}\"")
                .And.Contain("href=\"#error-content\"")
                .And.Contain("aria-labelledby=\"error-title\"")
                .And.Contain("id=\"error-title\"")
                .And.Contain("aria-label=\"Recovery actions\"")
                .And.Contain("aria-label=\"Request reference\">error-page-test-reference</code>")
                .And.NotContain("untrusted.example").And.NotContain(SensitiveMessage)
                .And.NotContain("class=\"frame\"");
            if (status == HttpStatusCode.Forbidden) html.Should().Contain("You do not have permission");
            if (status == HttpStatusCode.TooManyRequests) html.Should().Contain("Wait one minute");
            if (status == HttpStatusCode.InternalServerError)
                html.Should().Contain("Please try again later").And.NotContain("Stack Frames");
        }

        // The remaining probes exercise the non-development exception pipeline.
        if (environment == "Development") return;

        using var denied = await client.GetAsync(pathBase + "/?errorProbe=forbid403");
        denied.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        denied.Headers.Location.Should().NotBeNull();
        denied.Headers.Location!.AbsolutePath.Should().Be(pathBase + "/AccessDenied");
        using var accessDenied = await client.GetAsync(denied.Headers.Location);
        accessDenied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await accessDenied.Content.ReadAsStringAsync()).Should()
            .Contain("aria-label=\"Request reference\">denied-request-reference</code>");

        using var directAccessDenied = await client.GetAsync(pathBase + "/AccessDenied?RequestId=untrusted-reference");
        directAccessDenied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await directAccessDenied.Content.ReadAsStringAsync()).Should()
            .Contain("aria-label=\"Request reference\">error-page-test-reference</code>")
            .And.NotContain("denied-request-reference").And.NotContain("untrusted-reference");

        using var stylesheet = await client.GetAsync(stylesheetPath);
        stylesheet.StatusCode.Should().Be(HttpStatusCode.OK);
        stylesheet.Content.Headers.ContentType!.MediaType.Should().Be("text/css");

        foreach (var (probe, status) in new[]
                 {
                     ("throw", HttpStatusCode.InternalServerError),
                     ("503", HttpStatusCode.ServiceUnavailable),
                     ("599", (HttpStatusCode)599)
                 })
        {
            using var response = await client.GetAsync(pathBase + "/?errorProbe=" + probe);
            response.StatusCode.Should().Be(status);
            response.Headers.Location.Should().BeNull();
            response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
            response.Headers.CacheControl!.NoStore.Should().BeTrue();
            var html = await response.Content.ReadAsStringAsync();
            html.Should().Contain("Something went wrong").And.Contain("error-page-test-reference")
                .And.Contain($"href=\"{expectedHomePath}\"")
                .And.Contain($"href=\"{stylesheetPath}\"")
                .And.NotContain(SensitiveMessage).And.NotContain("InvalidOperationException")
                .And.NotContain("class=\"frame\"");
        }

        foreach (var probe in new[] { "400", "throw400" })
        {
            using var badRequest = await client.GetAsync(pathBase + "/?errorProbe=" + probe);
            badRequest.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            badRequest.Headers.Location.Should().BeNull();
            badRequest.Headers.CacheControl!.NoStore.Should().BeTrue();
            (await badRequest.Content.ReadAsStringAsync()).Should().Contain("Bad request")
                .And.Contain("aria-label=\"Request reference\">error-page-test-reference</code>")
                .And.Contain($"href=\"{expectedHomePath}\"").And.NotContain(SensitiveMessage);
        }

        using var validation = await client.GetAsync(pathBase + "/?errorProbe=validation400");
        validation.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await validation.Content.ReadAsStringAsync()).Should().Be("Check the submitted value.");

        using var notFound = await client.GetAsync(pathBase + "/?errorProbe=404");
        notFound.StatusCode.Should().Be(HttpStatusCode.NotFound);
        notFound.ScriptSource().Should().StartWith("script-src 'nonce-").And.NotContain("'unsafe-inline'");
        notFound.Headers.Location.Should().BeNull();
        notFound.Headers.CacheControl!.NoStore.Should().BeTrue();
        (await notFound.Content.ReadAsStringAsync()).Should().Contain("Page not found")
            .And.Contain("aria-label=\"Request reference\">error-page-test-reference</code>")
            .And.Contain($"href=\"{expectedHomePath}\"").And.NotContain("Something went wrong");

        using var thrownNotFound = await client.GetAsync(pathBase + "/?errorProbe=throw404");
        thrownNotFound.StatusCode.Should().Be(HttpStatusCode.NotFound);
        thrownNotFound.ScriptSource().Should().StartWith("script-src 'nonce-").And.NotContain("'unsafe-inline'");
        (await thrownNotFound.Content.ReadAsStringAsync()).Should().Contain("Page not found")
            .And.Contain("aria-label=\"Request reference\">error-page-test-reference</code>")
            .And.NotContain(SensitiveMessage);

        using var tooManyRequests = await client.GetAsync(pathBase + "/?errorProbe=429");
        tooManyRequests.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        tooManyRequests.Headers.Location.Should().BeNull();
        tooManyRequests.Headers.CacheControl!.NoStore.Should().BeTrue();
        (await tooManyRequests.Content.ReadAsStringAsync()).Should().Contain("Too many attempts")
            .And.NotContain("Return to page").And.NotContain("aria-current=\"page\"")
            .And.Contain("aria-label=\"Request reference\">error-page-test-reference</code>")
            .And.Contain($"href=\"{expectedHomePath}\"");

        // This anonymous API action returns NotFound outside Development, even when HTML is requested.
        using var apiNotFound = await client.GetAsync(pathBase + "/Api/Sample/Exception/NotFoundException");
        apiNotFound.Headers.Location.Should().BeNull();
        using var notFoundProblem = await ProblemDetailsAssertions.ReadProblemAsync(apiNotFound, 404);
        (await apiNotFound.Content.ReadAsStringAsync()).Should().NotContain("Page not found")
            .And.NotContain("<html");

        var registerRoute = Get.Endpoint.User.Identity.RegisterController.Register.RoutePattern;
        registerRoute.Should().NotBeNullOrWhiteSpace();
        var registerPath = pathBase + "/" + registerRoute.TrimStart('/');
        var invalidRegistration = new RegisterEmailRequest { Email = "invalid-email" };
        using var jsonRequest = new HttpRequestMessage(HttpMethod.Post, registerPath);
        jsonRequest.Content = JsonContent.Create(invalidRegistration);
        jsonRequest.Headers.Accept.ParseAdd("application/json");
        using var jsonResponse = await client.SendAsync(jsonRequest);
        using var expectedDocument = await ProblemDetailsAssertions.ReadProblemAsync(jsonResponse, 400);
        var expectedProblem = expectedDocument.RootElement.Deserialize<ValidationProblemDetails>();
        expectedProblem.Should().NotBeNull();
        expectedProblem.Errors.Should().NotBeEmpty();

        // The client still requests text/html; API validation must retain its JSON payload.
        using var apiValidation = await client.PostAsJsonAsync(registerPath, invalidRegistration);
        apiValidation.Headers.Location.Should().BeNull();
        using var actualDocument = await ProblemDetailsAssertions.ReadProblemAsync(apiValidation, 400);
        var actualProblem = actualDocument.RootElement.Deserialize<ValidationProblemDetails>();
        actualProblem.Should().NotBeNull();
        actualProblem.Type.Should().Be(expectedProblem.Type);
        actualProblem.Title.Should().Be(expectedProblem.Title);
        actualProblem.Errors.Should().BeEquivalentTo(expectedProblem.Errors);
        (await apiValidation.Content.ReadAsStringAsync()).Should().NotContain("<html")
            .And.NotContain("id=\"error-content\"").And.NotContain(stylesheetPath);

        var loginPath = pathBase + "/" + Get.Endpoint.User.Identity.LoginController.Login.RoutePattern!.TrimStart('/');
        using var invalidLogin = await client.PostAsJsonAsync(loginPath,
            new LoginRequest { Email = "missing-api-error-user@example.com", Password = "Invalid-password-123!" });
        using var loginProblem = await ProblemDetailsAssertions.ReadProblemAsync(invalidLogin, 401);
        loginProblem.RootElement.GetProperty("detail").GetString().Should().Be("Invalid email or password.");

        var refreshPath = pathBase + "/" + Get.Endpoint.User.Identity.LoginController.Refresh.RoutePattern!.TrimStart('/');
        using var invalidRefresh = await client.PostAsJsonAsync(refreshPath, new RefreshRequest { RefreshToken = "invalid" });
        invalidRefresh.Headers.WwwAuthenticate.Should().Contain(value => value.Scheme == "Bearer");
        using var refreshProblem = await ProblemDetailsAssertions.ReadProblemAsync(invalidRefresh, 401);

        client.DefaultRequestHeaders.Accept.Clear();
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        using var nonHtmlBadRequest = await client.GetAsync(pathBase + "/?errorProbe=400");
        nonHtmlBadRequest.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await nonHtmlBadRequest.Content.ReadAsStringAsync()).Should().BeEmpty();
        using var nonHtmlNotFound = await client.GetAsync(pathBase + "/?errorProbe=404");
        nonHtmlNotFound.StatusCode.Should().Be(HttpStatusCode.NotFound);
        nonHtmlNotFound.ScriptSource().Should().Be("script-src 'self' 'unsafe-inline'");
        (await nonHtmlNotFound.Content.ReadAsStringAsync()).Should().BeEmpty();
        using var nonHtml = await client.GetAsync(pathBase + "/?errorProbe=throw");
        nonHtml.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        nonHtml.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        (await nonHtml.Content.ReadAsStringAsync()).Should().NotContain(SensitiveMessage)
            .And.NotContain("<html");
    }

    [Theory]
    [DataInline("Development")]
    [DataInline("Staging")]
    [DataInline("Production")]
    public async Task Status_Page_Rendering_Failure_Should_Preserve_Status_And_Use_Redacted_Fallback(
        DrnTestContext context, string environment)
    {
        var configureServices = PageTestHelper.ConfigureSampleEnvironment(context, environment);
        var pageUtils = Substitute.For<IPageUtils>();
        pageUtils.RenderPageAsync(Arg.Any<string>(), Arg.Any<Action<BadRequestPageModel>>(), Arg.Any<HttpContext>())
            .Returns(_ => Task.FromException<string>(new InvalidOperationException(SensitiveMessage)));
        pageUtils.RenderPageAsync(Arg.Any<string>(), Arg.Any<Action<NotFoundPageModel>>(), Arg.Any<HttpContext>())
            .Returns(_ => Task.FromException<string>(new InvalidOperationException(SensitiveMessage)));
        pageUtils.RenderPageAsync(Arg.Any<string>(), Arg.Any<Action<TooManyRequestsPageModel>>(), Arg.Any<HttpContext>())
            .Returns(_ => Task.FromException<string>(new InvalidOperationException(SensitiveMessage)));
        pageUtils.RenderPageAsync(Arg.Any<string>(), Arg.Any<Action<ServerErrorPageModel>>(), Arg.Any<HttpContext>())
            .Returns(_ => Task.FromException<string>(new InvalidOperationException(SensitiveMessage)));
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services =>
            {
                configureServices(services);
                services.Configure<MvcOptions>(options => options.Filters.Add(new ErrorProbeFilter()));
                services.AddSingleton(pageUtils);
            }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new()
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");

        foreach (var status in new[] { HttpStatusCode.BadRequest, HttpStatusCode.NotFound, HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable })
        {
            using var response = await client.GetAsync("/?errorProbe=" + (int)status);

            response.StatusCode.Should().Be(status);
            response.Headers.Location.Should().BeNull();
            response.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
            response.Headers.CacheControl!.NoStore.Should().BeTrue();
            (await response.Content.ReadAsStringAsync()).Should()
                .Be($"{status} {(int)status} TraceId: error-page-test-reference");
        }

        await pageUtils.Received(1).RenderPageAsync(
            Arg.Any<string>(), Arg.Any<Action<BadRequestPageModel>>(), Arg.Any<HttpContext>());
        await pageUtils.Received(1).RenderPageAsync(
            Arg.Any<string>(), Arg.Any<Action<NotFoundPageModel>>(), Arg.Any<HttpContext>());
        await pageUtils.Received(1).RenderPageAsync(
            Arg.Any<string>(), Arg.Any<Action<TooManyRequestsPageModel>>(), Arg.Any<HttpContext>());
        await pageUtils.Received(1).RenderPageAsync(
            Arg.Any<string>(), Arg.Any<Action<ServerErrorPageModel>>(), Arg.Any<HttpContext>());
    }

    [Theory]
    [DataInline]
    public async Task Startup_Should_Expose_Page_Defaults_And_Reject_A_Missing_Override(DrnTestContext context)
    {
        var configureServices = PageTestHelper.ConfigureSampleEnvironment(context, "Production");
        string?[]? defaults = null;
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services =>
            {
                configureServices(services);
                services.PostConfigure<DrnPageOptions>(options =>
                {
                    defaults ??= [options.BadRequestPage, options.NotFoundPage, options.TooManyRequestsPage, options.ServerErrorPage,
                        options.Confirmation.ResultPage, options.MfaRedirection.LoginUrl, options.MfaRedirection.LogoutUrl,
                        options.MfaRedirection.MfaSetupUrl, options.MfaRedirection.MfaLoginUrl];
                    options.MfaRedirection.Enabled.Should().BeTrue();
                    options.NotFoundPage = "/Errors/Missing";
                });
            }));
        await context.ContainerContext.BindExternalDependenciesAsync();

        Action createClient = () => _ = application.CreateClient(new()
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });

        createClient.Should().Throw<ConfigurationException>()
            .WithMessage("*NotFoundPage*'/Errors/Missing'*could not be found*");
        defaults.Should().Equal(Get.Page.Root.BadRequest, Get.Page.Root.NotFound, Get.Page.Root.TooManyRequests, Get.Page.Root.SomethingWentWrong,
            Get.Page.User.ConfirmationResult, Get.Page.User.Login, Get.Page.User.Logout,
            Get.Page.User.Management.EnableAuthenticator, Get.Page.User.LoginWith2Fa);
    }

    private sealed class ErrorProbeFilter : IAsyncPageFilter
    {
        public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

        public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
        {
            context.HttpContext.TraceIdentifier = "error-page-test-reference";
            var probe = context.HttpContext.Request.Query["errorProbe"].ToString();
            if (probe.Length == 0)
            {
                await next();
                return;
            }

            if (probe is "404" or "throw404")
            {
                var http = context.HttpContext;
                CspFor.UseSelf(http);
                http.Response.OnStarting(() =>
                {
                    CspFor.UseInline(http);
                    return Task.CompletedTask;
                });
            }

            if (probe == "throw")
                throw new InvalidOperationException(SensitiveMessage);
            if (probe == "throw404")
                ScopeContext.Problem.NotFound(SensitiveMessage);
            if (probe == "throw400")
                ScopeContext.Problem.Validation(SensitiveMessage);
            if (probe == "forbid403")
            {
                context.HttpContext.TraceIdentifier = "denied-request-reference";
                context.Result = new ForbidResult(IdentityConstants.ApplicationScheme);
                return;
            }
            if (probe == "validation400")
            {
                context.Result = new ContentResult
                {
                    StatusCode = StatusCodes.Status400BadRequest,
                    ContentType = "text/plain",
                    Content = "Check the submitted value."
                };
                return;
            }
            if (probe is "invalid-model" or "validation-problem")
            {
                context.ModelState.AddModelError("Input.Name", "Enter a name.");
                context.ModelState.AddModelError(string.Empty, "Review the form.");
                context.Result = probe == "invalid-model"
                    ? new PageResult()
                    : new ObjectResult(new ValidationProblemDetails(context.ModelState) { Status = 422 });
                return;
            }
            if (probe == "validation-html")
            {
                context.HttpContext.Response.Headers["X-DRN-Validation"] = "true";
                context.Result = new ContentResult
                {
                    StatusCode = StatusCodes.Status422UnprocessableEntity,
                    ContentType = "text/html",
                    Content = "<p>Review the form.</p>"
                };
                return;
            }

            context.Result = new StatusCodeResult(int.Parse(probe));
        }
    }
}
