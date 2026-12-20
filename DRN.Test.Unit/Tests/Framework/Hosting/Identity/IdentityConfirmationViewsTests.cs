using DRN.Framework.Hosting;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Controllers;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public class IdentityConfirmationViewsTests
{
    [Theory]
    [DataInlineUnit(" ")]
    [DataInlineUnit("Confirm\r\nmessage")]
    public async Task Confirmation_Startup_Check_Should_Reject_Invalid_Subjects_Without_A_Page(string subject)
    {
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterFallback(services);
        services.Configure<IdentityConfirmationOptions>(options => options.Subject = subject);
        using var provider = services.BuildServiceProvider();
        var check = provider.GetServices<IDrnStartupCheck>().OfType<IdentityConfirmationStartupCheck>().Single();
        Func<Task> validate = () => check.ValidateAsync();
        await validate.Should().ThrowAsync<OptionsValidationException>().WithMessage("*subject*");
    }

    [Theory]
    [DataInlineUnit(null, null, null, true)]
    [DataInlineUnit("/User/ConfirmationResult", "~/account/welcome", "~/account/error", true)]
    [DataInlineUnit("/ConfirmationResult", "~", "~", true)]
    [DataInlineUnit("User/ConfirmationResult", null, null, false)]
    [DataInlineUnit("/User/ConfirmationResult.cshtml", null, null, false)]
    [DataInlineUnit("/../ConfirmationResult", null, null, false)]
    [DataInlineUnit(null, "//example.com", null, false)]
    [DataInlineUnit(null, "~//example.com", null, false)]
    [DataInlineUnit(null, "https://example.com/welcome", null, false)]
    [DataInlineUnit(null, null, "//example.com", false)]
    [DataInlineUnit(null, null, "https://example.com/error", false)]
    public void Standalone_Confirmation_Should_Validate_Page_And_Redirects(
        string? resultPage, string? successUrl, string? failureUrl, bool valid)
    {
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterFallback(services);
        services.Configure<DrnPageOptions>(options =>
        {
            options.Confirmation.ResultPage = resultPage;
            options.Confirmation.SuccessRedirectUrl = successUrl;
            options.Confirmation.FailureRedirectUrl = failureUrl;
        });
        using var provider = services.BuildServiceProvider();
        Action validate = () => _ = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value;
        if (valid)
            validate.Should().NotThrow();
        else
            validate.Should().Throw<OptionsValidationException>().WithMessage("*Confirmation.*");
    }

    [Theory]
    [DataInlineUnit("application/json;q=0.9, text/html;q=0.9", true)]
    [DataInlineUnit("application/json;q=0.9, text/html;q=0.8", false)]
    [DataInlineUnit("text/html;q=0", false)]
    public async Task IdentityConfirmationViews_Should_Handle_Accept_TieBreaking_And_FailureRedirect_Headers(
        string acceptHeader, bool expectsBrowserView)
    {
        var services = new ServiceCollection();
        services.Configure<DrnPageOptions>(options => options.Confirmation.FailureRedirectUrl = "~/confirm-failed");
        services.AddTransient<IdentityConfirmationViews>();
        await using var provider = services.BuildServiceProvider();

        var http = new DefaultHttpContext { RequestServices = provider };
        http.Request.PathBase = "/app";
        http.Request.Headers.Accept = acceptHeader;

        var views = IdentityConfirmationViews.ForBrowser(http);
        (views != null).Should().Be(expectsBrowserView);
        if (views == null)
            return;

        var browserResult = await views.BrowserResultAsync(http, confirmed: false, changingEmail: false);
        var redirect = browserResult.Should().BeOfType<RedirectHttpResult>().Which;
        redirect.Url.Should().Be("/app/confirm-failed");
        http.Response.Headers.CacheControl.ToString().Should().Be("no-store");
        http.Response.Headers["Referrer-Policy"].ToString().Should().Be("no-referrer");

        var failureHttp = new DefaultHttpContext { RequestServices = provider };
        failureHttp.Request.PathBase = "/app";
        failureHttp.Request.Headers.Accept = acceptHeader;
        var failureResult = await views.RenderResultAsync(failureHttp, StatusCodes.Status400BadRequest, changingEmail: false);
        failureResult.Should().BeOfType<LocalRedirectResult>().Which.Url.Should().Be("/app/confirm-failed");
        failureHttp.Response.Headers.CacheControl.ToString().Should().Be("no-store");
        failureHttp.Response.Headers["Referrer-Policy"].ToString().Should().Be("no-referrer");
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Confirmation_Filter_Should_Keep_400_On_Render_Failure_And_Propagate_Request_Cancellation(bool canceled)
    {
        var services = new ServiceCollection();
        var pages = Substitute.For<IPageUtils>();
        services.AddSingleton(pages);
        services.Configure<DrnPageOptions>(options => options.Confirmation.ResultPage = "/User/ConfirmationResult");
        services.AddTransient<IdentityConfirmationViews>();
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider, RequestAborted = new CancellationToken(canceled) };
        http.Request.Headers.Accept = "text/html";
        pages.RenderPageAsync<ConfirmationResultModel>(Arg.Any<string>(), Arg.Any<Action<ConfirmationResultModel>>(), http)
            .Returns(canceled ? Task.FromCanceled<string>(http.RequestAborted)
                : Task.FromException<string>(new InvalidOperationException("View rendering unavailable.")));
        var action = new ActionContext(http, new(), new());
        var original = new BadRequestObjectResult("Invalid request.");
        var context = new ResultExecutingContext(action, [], original, new object());
        var calls = 0;
        Func<Task> execute = () => new ConfirmationEmailQueryAttribute().OnResultExecutionAsync(context, () =>
        {
            calls++;
            return Task.FromResult(new ResultExecutedContext(action, [], context.Result, context.Controller));
        });

        if (canceled)
            await execute.Should().ThrowAsync<OperationCanceledException>();
        else
            await execute();
        calls.Should().Be(canceled ? 0 : 1);
        context.Result.Should().BeSameAs(original);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Disabled_Result_Page_Should_Keep_Only_The_Configured_Confirmation_Redirect(bool redirectSuccess)
    {
        var services = new ServiceCollection();
        services.Configure<DrnPageOptions>(options =>
        {
            options.Confirmation.ResultPage = null;
            if (redirectSuccess) options.Confirmation.SuccessRedirectUrl = "/confirmed";
            else options.Confirmation.FailureRedirectUrl = "/retry";
        });
        services.AddTransient<IdentityConfirmationViews>();
        using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        http.Request.PathBase = "/app";
        http.Request.Headers.Accept = "application/json";
        IdentityConfirmationViews.ForBrowser(http).Should().BeNull();
        http.Request.Headers.Accept = "text/html";
        var views = IdentityConfirmationViews.ForBrowser(http)!;

        (await views.BrowserResultAsync(http, !redirectSuccess, changingEmail: false)).Should().BeNull();
        var result = await views.BrowserResultAsync(http, redirectSuccess, changingEmail: false);
        result.Should().BeOfType<RedirectHttpResult>().Which.Url.Should().Be(redirectSuccess ? "/app/confirmed" : "/app/retry");
        http.Response.Headers.CacheControl.ToString().Should().Be("no-store");
        http.Response.Headers["Referrer-Policy"].ToString().Should().Be("no-referrer");
    }

    [Theory]
    [DataInlineUnit((string?)null, "~/confirmed", "none", true)]
    [DataInlineUnit("/User/ConfirmationResult", null, "none", false)]
    [DataInlineUnit("/User/ConfirmationResult", null, "unresolvable-pageutils", false)]
    [DataInlineUnit("/User/ConfirmationResult", null, "scoped", true)]
    public async Task Standalone_Resend_Queue_Should_Require_Resolvable_IPageUtils_At_Startup_Only_When_ResultPage_Is_Configured(
        string? resultPage, string? successRedirectUrl, string rendererMode, bool valid)
    {
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        IdentityEmailDelivery.RegisterResendQueue(services);
        services.Configure<DrnPageOptions>(options =>
        {
            options.Confirmation.ResultPage = resultPage;
            options.Confirmation.SuccessRedirectUrl = successRedirectUrl;
        });
        if (rendererMode == "unresolvable-pageutils")
            services.AddTransient<IPageUtils, PageUtils>();
        else if (rendererMode == "scoped")
            services.AddScoped(_ => Substitute.For<IPageUtils>());

        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = rendererMode != "unresolvable-pageutils" });
        var startupService = provider.GetServices<IHostedService>().OfType<IdentityConfirmationStartupCheck>().Single();
        var startupCheck = provider.GetServices<IDrnStartupCheck>().OfType<IdentityConfirmationStartupCheck>().Single();

        Func<Task> startHostedService = () => startupService.StartAsync(CancellationToken.None);
        Func<Task> runStartupCheck = () => startupCheck.ValidateAsync(CancellationToken.None);
        if (valid)
        {
            await startHostedService.Should().NotThrowAsync();
            await runStartupCheck.Should().NotThrowAsync();
        }
        else
        {
            var hostedFailure = await startHostedService.Should().ThrowAsync<ConfigurationException>()
                .WithMessage("*ResultPage*IPageUtils*");
            hostedFailure.Which.InnerException.Should().BeOfType<InvalidOperationException>();
            var checkFailure = await runStartupCheck.Should().ThrowAsync<ConfigurationException>()
                .WithMessage("*ResultPage*IPageUtils*");
            checkFailure.Which.InnerException.Should().BeOfType<InvalidOperationException>();
        }
    }
}
