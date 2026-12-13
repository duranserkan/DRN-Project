using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Middlewares.ExceptionHandler;

public class AccessDeniedPageTests
{
    [Theory]
    [DataInlineUnit(true, false, true, false, 1)]
    [DataInlineUnit(true, true, true, false, 1)]
    [DataInlineUnit(false, false, true, false, 0)]
    [DataInlineUnit(true, false, false, false, 0)]
    [DataInlineUnit(true, false, true, true, 0)]
    public async Task Identity_Should_Preserve_Denied_References_Once_When_TempData_Is_Available(
        bool automatic, bool manual, bool hasTempData, bool startResponse, int saves)
    {
        var factory = Substitute.For<ITempDataDictionaryFactory>();
        var tempData = Substitute.For<ITempDataDictionary>();
        var services = new ServiceCollection();
        if (hasTempData) services.AddSingleton(factory);
        services.AddDrnIdentity<IdentityUser>(identity => identity.ApplicationCookie.PreserveAccessDeniedRequestId = automatic);
        var response = Substitute.For<IHttpResponseFeature>();
        response.Headers.Returns(new HeaderDictionary());
        var calls = 0;
        services.ConfigureApplicationCookie(cookie =>
        {
            cookie.Events.OnRedirectToAccessDenied = context =>
            {
                calls++;
                context.Response.Redirect(context.RedirectUri);
                if (startResponse) response.HasStarted.Returns(true);
                return Task.CompletedTask;
            };
            if (manual) cookie.Events.PreserveAccessDeniedRequestId();
        });
        await using var provider = services.BuildServiceProvider();
        Dictionary<object, object?> items = [];
        var http = new DefaultHttpContext { RequestServices = provider, TraceIdentifier = "denied-reference", Items = items };
        http.Features.Set(response);
        factory.GetTempData(http).Returns(tempData);
        var scheme = new AuthenticationScheme(IdentityConstants.ApplicationScheme, null, typeof(CookieAuthenticationHandler));
        var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme.Name);

        await options.Events.RedirectToAccessDenied(new RedirectContext<CookieAuthenticationOptions>(
            http, scheme, options, new AuthenticationProperties(), "/gateway/denied"));

        calls.Should().Be(1);
        http.Response.StatusCode.Should().Be(StatusCodes.Status302Found);
        http.Response.Headers.Location.ToString().Should().Be("/gateway/denied");
        factory.Received(saves).GetTempData(http);
        tempData.Received(saves).Save();
        if (saves > 0)
            tempData.Received()[AccessDeniedPageModel.RequestIdTempDataKey] = "denied-reference";
    }

    [Theory]
    [DataInlineUnit(302)]
    [DataInlineUnit(403)]
    [DataInlineUnit(401)]
    public async Task Reference_Preservation_Should_Await_Existing_Callback_And_Only_Save_For_Redirects(int status)
    {
        var factory = Substitute.For<ITempDataDictionaryFactory>();
        var tempData = Substitute.For<ITempDataDictionary>();
        var services = new ServiceCollection();
        services.AddSingleton(factory);
        await using var provider = services.BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = provider, TraceIdentifier = "denied-reference" };
        factory.GetTempData(context).Returns(tempData);
        var callbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var options = new CookieAuthenticationOptions();
        options.Events.OnRedirectToAccessDenied = async redirect =>
        {
            calls++;
            callbackStarted.SetResult();
            await releaseCallback.Task;
            redirect.Response.StatusCode = status;
            if (status == 302)
                redirect.Response.Headers.Location = redirect.RedirectUri;
        };
        options.Events.PreserveAccessDeniedRequestId();
        var redirectContext = new RedirectContext<CookieAuthenticationOptions>(context,
            new AuthenticationScheme("test", null, typeof(CookieAuthenticationHandler)), options,
            new AuthenticationProperties(), "/gateway/AccessDenied");

        var redirectTask = options.Events.OnRedirectToAccessDenied(redirectContext);
        try
        {
            await callbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            redirectTask.IsCompleted.Should().BeFalse();
            factory.DidNotReceive().GetTempData(Arg.Any<HttpContext>());
        }
        finally
        {
            releaseCallback.TrySetResult();
        }
        await redirectTask.WaitAsync(TimeSpan.FromSeconds(5));

        calls.Should().Be(1);
        context.Response.StatusCode.Should().Be(status);
        if (status == 302)
        {
            context.Response.Headers.Location.ToString().Should().Be("/gateway/AccessDenied");
            tempData.Received()[AccessDeniedPageModel.RequestIdTempDataKey] = "denied-reference";
            tempData.Received(1).Save();
        }
        else
        {
            context.Response.Headers.Location.ToString().Should().BeEmpty();
            factory.DidNotReceive().GetTempData(Arg.Any<HttpContext>());
            tempData.DidNotReceive().Save();
        }
    }

    [Fact]
    public void Page_Should_Consume_Original_Reference_Once_And_Then_Use_Current_Request()
    {
        var provider = Substitute.For<ITempDataProvider>();
        var stored = new Dictionary<string, object> { [AccessDeniedPageModel.RequestIdTempDataKey] = "denied-reference" };
        provider.LoadTempData(Arg.Any<HttpContext>()).Returns(_ => new Dictionary<string, object>(stored));
        provider.When(value => value.SaveTempData(Arg.Any<HttpContext>(), Arg.Any<IDictionary<string, object>>()))
            .Do(call => stored = [with(call.Arg<IDictionary<string, object>>())]);

        var first = new DefaultHttpContext { TraceIdentifier = "redirect-reference" };
        var model = new AccessDeniedPageModel
        {
            PageContext = new PageContext { HttpContext = first },
            TempData = new TempDataDictionary(first, provider)
        };
        model.OnGet();
        model.RequestId.Should().Be("denied-reference");
        first.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        model.TempData.Save();
        stored.Should().BeEmpty();

        var direct = new DefaultHttpContext { TraceIdentifier = "direct-reference" };
        direct.Request.QueryString = new QueryString("?RequestId=untrusted-reference");
        var directModel = new AccessDeniedPageModel
        {
            PageContext = new PageContext { HttpContext = direct },
            TempData = new TempDataDictionary(direct, provider)
        };
        directModel.OnGet();
        directModel.RequestId.Should().Be("direct-reference");
        direct.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }
}
