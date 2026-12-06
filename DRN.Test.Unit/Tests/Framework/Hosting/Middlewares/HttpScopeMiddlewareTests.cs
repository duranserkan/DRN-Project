using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Logging.Diagnostics;
using DRN.Test.Unit.Tests.Framework.Utils.Logging;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Middlewares;

public class HttpScopeMiddlewareTests
{
    [Theory]
    [DataInlineUnit("192.0.2.1", false)]
    [DataInlineUnit("2001:db8::1", false)]
    [DataInlineUnit(null, false)]
    [DataInlineUnit("192.0.2.1", true)]
    public async Task Request_Diagnostics_Should_Capture_Ip_Without_Runtime_Name_Redaction(
        DrnTestContextUnit services, string? ipAddress, bool redactIp)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/reports";
        context.Request.QueryString = new QueryString("?code=query-probe&id=42");
        context.Request.Headers["l5d-client-id"] = "client-identity-probe";
        context.Connection.RemoteIpAddress = ipAddress == null ? null : System.Net.IPAddress.Parse(ipAddress);
        var settings = services.GetRequiredService<IAppSettings>();
        var log = new ScopedLog(settings, DiagnosticTestSupport.Sanitizer(new DiagnosticLogOptions
        {
            SensitiveFields = redactIp ? ["ipadd"] : []
        }));
        var middleware = new HttpScopeMiddleware(http =>
        {
            http.Features.Get<IScopedLog>().Should().BeSameAs(log);
            http.SetEndpoint(new RouteEndpoint(static _ => Task.CompletedTask, RoutePatternFactory.Parse("/reports"), 0,
                EndpointMetadataCollection.Empty, "reports"));
            return HttpScopeMiddleware.CaptureRoutedQueryAsync(http, _ => Task.CompletedTask);
        });

        await middleware.InvokeAsync(context, log, Substitute.For<IScopedUser>(), services,
            Substitute.For<ILogger<HttpScopeMiddleware>>(), settings, Substitute.For<IDrnExceptionHandler>());

        log.ToString().Should().Contain("query-probe");
        log.GetLogs()["Request_IpAddress"].Should().Be(ipAddress ?? string.Empty);
        (context.Connection.RemoteIpAddress?.ToString()).Should().Be(ipAddress);
        log.GetLogs()["Request_QueryString"].ToString().Should().Contain("id=42");
        log.GetLogs()["Request_l5d-client-id"].Should().Be("client-identity-probe");
        context.Request.Headers["l5d-client-id"].ToString().Should().Be("client-identity-probe");
        context.Request.QueryString.Value.Should().Contain("query-probe");
    }

    [Theory]
    [DataInlineUnit("/Api/User/SampleIdentityRegister/ConfirmEmail", "confirmation-route")]
    [DataInlineUnit("/account/verify", "confirmation-route")]
    [DataInlineUnit("/Api/User/NexusIdentityRegister/confirmemail/", "plain-route")]
    [DataInlineUnit("/account/verify", "unmatched")]
    [DataInlineUnit("/account/verify", "method-rejected")]
    public async Task Confirmation_And_Non_Route_Queries_Should_Stay_Out_Of_Scoped_Diagnostics(
        DrnTestContextUnit services, string path, string endpointKind)
    {
        var context = new DefaultHttpContext();
        context.Request.PathBase = "/gateway";
        context.Request.Path = path;
        context.Request.QueryString = new QueryString("?userId=test&code=synthetic-proof&changedEmail=fixture%40example.org");
        var settings = services.GetRequiredService<IAppSettings>();
        var log = new ScopedLog(settings, DiagnosticTestSupport.Sanitizer());
        var middleware = new HttpScopeMiddleware(http =>
        {
            Endpoint? endpoint = endpointKind switch
            {
                "confirmation-route" => new RouteEndpoint(static _ => Task.CompletedTask, RoutePatternFactory.Parse(path), 0,
                    new EndpointMetadataCollection(typeof(IdentityRegisterControllerBase<IdentityUser>)
                        .GetMethod(nameof(IdentityRegisterControllerBase<IdentityUser>.ConfirmEmail))!.GetCustomAttributes(true)),
                    "email confirmation"),
                "plain-route" => new RouteEndpoint(static _ => Task.CompletedTask, RoutePatternFactory.Parse(path), 0,
                    EndpointMetadataCollection.Empty, "confirmation fallback"),
                "method-rejected" => new Endpoint(static _ => Task.CompletedTask, EndpointMetadataCollection.Empty, "405 HTTP Method Not Supported"),
                "unmatched" => null,
                _ => throw new ArgumentOutOfRangeException(nameof(endpointKind), endpointKind, null)
            };
            if (endpoint != null)
                http.SetEndpoint(endpoint);
            return HttpScopeMiddleware.CaptureRoutedQueryAsync(http, _ => Task.CompletedTask);
        });
        await middleware.InvokeAsync(context, log, Substitute.For<IScopedUser>(),
            services, Substitute.For<ILogger<HttpScopeMiddleware>>(), settings, Substitute.For<IDrnExceptionHandler>());

        log.GetLogs().Should().NotContainKey("Request_QueryString");
        log.GetLogs()["Request_Path"].Should().Be("/gateway" + path);
        context.Request.Query["code"].ToString().Should().Be("synthetic-proof");
    }

    [Theory]
    [DataInlineUnit("Connect")]
    [DataInlineUnit("Send")]
    public async Task Unhandled_Smtp_Delivery_Failure_Should_Record_Stage_In_Scoped_Diagnostics(
        DrnTestContextUnit services, string stageName)
    {
        var context = new DefaultHttpContext();
        context.Request.Protocol = "HTTP/1.1";
        context.Request.Path = "/Api/User/SampleIdentityRegister/Register";
        var settings = services.GetRequiredService<IAppSettings>();
        var log = new ScopedLog(settings, DiagnosticTestSupport.Sanitizer());
        var exceptionHandler = Substitute.For<IDrnExceptionHandler>();
        var stage = Enum.Parse<SmtpDeliveryStage>(stageName);
        var failure = new SmtpDeliveryException(stage);
        var middleware = new HttpScopeMiddleware(_ => Task.FromException(failure));

        await middleware.InvokeAsync(context, log, Substitute.For<IScopedUser>(), services,
            Substitute.For<ILogger<HttpScopeMiddleware>>(), settings, exceptionHandler);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        log.GetLogs()["SmtpDeliveryStage"].Should().Be(stageName);
        await exceptionHandler.Received(1).HandleExceptionAsync(context, failure);
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("")]
    [DataInlineUnit("client-identity-probe")]
    public async Task Client_Identity_Should_Omit_Empty_Values_And_Ignore_Runtime_Name_Paths(
        DrnTestContextUnit services, string? clientId)
    {
        var context = new DefaultHttpContext();
        if (clientId != null) context.Request.Headers["l5d-client-id"] = clientId;
        var settings = services.GetRequiredService<IAppSettings>();
        var log = new ScopedLog(settings, DiagnosticTestSupport.Sanitizer(new DiagnosticLogOptions
        {
            SensitiveFieldPaths = ["Request_l5d-client-id"]
        }));
        var middleware = new HttpScopeMiddleware(_ => Task.CompletedTask);

        await middleware.InvokeAsync(context, log, Substitute.For<IScopedUser>(), services,
            Substitute.For<ILogger<HttpScopeMiddleware>>(), settings, Substitute.For<IDrnExceptionHandler>());

        if (string.IsNullOrEmpty(clientId))
            log.GetLogs().Should().NotContainKey("Request_l5d-client-id");
        else
            log.GetLogs()["Request_l5d-client-id"].Should().Be(clientId);
    }

    [Theory]
    [DataInlineUnit(false, false, 302, 303)]
    [DataInlineUnit(true, false, 302, 303)]
    [DataInlineUnit(false, true, 302, 303)]
    [DataInlineUnit(true, true, 302, 303)]
    [DataInlineUnit(false, false, 307, 307)]
    [DataInlineUnit(true, false, 308, 308)]
    public async Task Redirect_Should_Be_Normalized_Before_Start_And_Logged_After_Completion(
        DrnTestContextUnit services, bool startInEndpoint, bool explicitCacheControl, int status, int expectedStatus)
    {
        var response = new LifecycleResponseFeature();
        var http = new DefaultHttpContext();
        http.Features.Set<IHttpResponseFeature>(response);
        http.Request.Protocol = "HTTP/1.1";
        http.Request.Path = "/redirect";
        var settings = services.GetRequiredService<IAppSettings>();
        var log = new ScopedLog(settings, DiagnosticTestSupport.Sanitizer());
        var logger = Substitute.For<ILogger<HttpScopeMiddleware>>();
        logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        var middleware = new HttpScopeMiddleware(async context =>
        {
            context.Response.StatusCode = status;
            context.Response.Headers.Location = "/destination";
            if (explicitCacheControl)
                context.Response.Headers.CacheControl = "private, max-age=60";
            if (startInEndpoint)
                await response.StartAsync();
        });

        await middleware.InvokeAsync(http, log, Substitute.For<IScopedUser>(), services, logger,
            settings, Substitute.For<IDrnExceptionHandler>());

        logger.ReceivedCalls().Should().NotContain(call => call.GetMethodInfo().Name == "Log");
        if (!startInEndpoint)
        {
            http.Response.StatusCode.Should().Be(status);
            await response.StartAsync();
        }

        http.Response.StatusCode.Should().Be(expectedStatus);
        http.Response.Headers.Location.ToString().Should().Be("/destination");
        http.Response.Headers.CacheControl.ToString().Should().Be(explicitCacheControl
            ? "private, max-age=60"
            : "no-store, no-cache, must-revalidate");
        Action changeStatusAfterStart = () => http.Response.StatusCode = StatusCodes.Status200OK;
        changeStatusAfterStart.Should().Throw<InvalidOperationException>();
        await response.CompleteAsync();

        log.GetLogs()["Response_StatusCode"].Should().Be(expectedStatus);
        logger.ReceivedCalls().Count(call => call.GetMethodInfo().Name == "Log").Should().Be(1);
    }

    [Theory]
    [DataInlineUnit]
    public async Task Aborted_Request_Should_Log_Without_Completion_And_Not_Log_Twice(DrnTestContextUnit services)
    {
        using var cancellation = new CancellationTokenSource();
        var response = new LifecycleResponseFeature();
        var http = new DefaultHttpContext { RequestAborted = cancellation.Token };
        http.Features.Set<IHttpResponseFeature>(response);
        http.Request.Protocol = "HTTP/1.1";
        http.Request.Path = "/aborted";
        var settings = services.GetRequiredService<IAppSettings>();
        var log = new ScopedLog(settings, DiagnosticTestSupport.Sanitizer());
        var logger = Substitute.For<ILogger<HttpScopeMiddleware>>();
        logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        var middleware = new HttpScopeMiddleware(context =>
        {
            context.Response.StatusCode = 400;
            cancellation.Cancel();
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(http, log, Substitute.For<IScopedUser>(), services, logger,
            settings, Substitute.For<IDrnExceptionHandler>());

        http.Response.StatusCode.Should().Be(400);
        log.GetLogs()["Response_StatusCode"].Should().Be(400);
        logger.ReceivedCalls().Count(call => call.GetMethodInfo().Name == "Log").Should().Be(1);
        await response.CompleteAsync();
        logger.ReceivedCalls().Count(call => call.GetMethodInfo().Name == "Log").Should().Be(1);
    }

    [Theory]
    [DataInlineUnit]
    public async Task Started_Response_Failure_Should_Preserve_Status_And_Propagate_Original_Exception(DrnTestContextUnit services)
    {
        var response = new LifecycleResponseFeature();
        var http = new DefaultHttpContext();
        http.Features.Set<IHttpResponseFeature>(response);
        http.Request.Protocol = "HTTP/1.1";
        http.Request.Path = "/started";
        var settings = services.GetRequiredService<IAppSettings>();
        var log = new ScopedLog(settings, DiagnosticTestSupport.Sanitizer());
        var exceptionHandler = Substitute.For<IDrnExceptionHandler>();
        var original = new InvalidOperationException("Original streaming failure");
        var middleware = new HttpScopeMiddleware(async context =>
        {
            context.Response.StatusCode = 202;
            await response.StartAsync();
            throw original;
        });

        Func<Task> invoke = () => middleware.InvokeAsync(http, log, Substitute.For<IScopedUser>(), services,
            Substitute.For<ILogger<HttpScopeMiddleware>>(), settings, exceptionHandler);

        (await invoke.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(original);
        http.Response.StatusCode.Should().Be(202);
        await exceptionHandler.DidNotReceive().HandleExceptionAsync(Arg.Any<HttpContext>(), Arg.Any<Exception>());
    }

    // Model server callback ordering and reject status changes after headers are sent.
    private sealed class LifecycleResponseFeature : HttpResponseFeature, IHttpResponseFeature
    {
        private readonly Stack<(Func<object, Task> Callback, object State)> _starting = new();
        private readonly Stack<(Func<object, Task> Callback, object State)> _completed = new();
        private bool _started;

        public override bool HasStarted => _started;
        // The base property is not virtual, so enforce the guard through the feature contract.
        int IHttpResponseFeature.StatusCode
        {
            get => base.StatusCode;
            set
            {
                if (_started)
                    throw new InvalidOperationException("Response already started.");
                base.StatusCode = value;
            }
        }

        public override void OnStarting(Func<object, Task> callback, object state) => _starting.Push((callback, state));
        public override void OnCompleted(Func<object, Task> callback, object state) => _completed.Push((callback, state));

        public async Task StartAsync()
        {
            while (_starting.TryPop(out var entry))
                await entry.Callback(entry.State);
            _started = true;
        }

        public async Task CompleteAsync()
        {
            while (_completed.TryPop(out var entry))
                await entry.Callback(entry.State);
        }
    }
}
