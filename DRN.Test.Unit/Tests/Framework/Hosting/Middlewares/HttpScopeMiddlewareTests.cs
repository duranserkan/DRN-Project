using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Logging.Diagnostics;
using DRN.Framework.Utils.Scope;
using DRN.Test.Unit.Tests.Framework.Utils.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Middlewares;

public class HttpScopeMiddlewareTests
{
    [Theory]
    [DataInlineUnit("account-1", true)]
    [DataInlineUnit("account-2", false)]
    public async Task Request_Log_Should_Only_Attribute_An_Unambiguous_Account(
        DrnTestContextUnit services, string otherSubject, bool agreed)
    {
        var user = new ScopedUser();
        var log = new ScopedLog(services.GetRequiredService<IAppSettings>(), DiagnosticTestSupport.Policy());
        ScopeContext.InitializeForTest(services, scopedLog: log, scopedUser: user);
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal([
                new ClaimsIdentity([new Claim("sub", "account-1"), new Claim(ClaimTypes.Name, "private-name")], "primary"),
                new ClaimsIdentity([new Claim("sub", otherSubject)], "secondary")
            ])
        };
        var middleware = new ScopedUserMiddleware(_ => Task.CompletedTask);

        await middleware.InvokeAsync(http, user, log, Options.Create(new CookiePolicyOptions()));

        user.Id.Should().Be("account-1");
        if (agreed)
            log.GetLogs()["User_Id"].Should().Be("account-1");
        else
            log.GetLogs().Should().NotContainKey("User_Id");
        log.ToString().Should().NotContain("private-name");
    }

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
        context.Request.QueryString = new QueryString("?code=query-probe&id=42&id=a%26b");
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
                new EndpointMetadataCollection(new LogQueryParamsAttribute("code"), new LogQueryParamsAttribute("ID")), "reports"));
            return HttpScopeMiddleware.CaptureRoutedQueryAsync(http, _ => Task.CompletedTask);
        });

        await middleware.InvokeAsync(context, log, Substitute.For<IScopedUser>(), services,
            Substitute.For<ILogger<HttpScopeMiddleware>>(), settings, Substitute.For<IDrnExceptionHandler>());

        log.ToString().Should().NotContain("query-probe");
        log.GetLogs()["Request_IpAddress"].Should().Be(ipAddress ?? string.Empty);
        (context.Connection.RemoteIpAddress?.ToString()).Should().Be(ipAddress);
        log.GetLogs()["Request_QueryString"].Should().Be("code=&id=42&id=a%26b");
        log.GetLogs()["Request_l5d-client-id"].Should().Be("client-identity-probe");
        context.Request.Headers["l5d-client-id"].ToString().Should().Be("client-identity-probe");
        context.Request.QueryString.Value.Should().Contain("query-probe");
    }

    [Theory]
    [DataInlineUnit("?flag&id=42&code=private", "flag=&id=42&code=")]
    [DataInlineUnit("?bad%25GG=private&id=42&id=a%26b", "id=42&id=a%26b")]
    [DataInlineUnit("?id=bad%25GG&code=private", DiagnosticSanitizer.Invalid)]
    public async Task Scoped_Query_Should_Preserve_Selected_Values_When_An_Unselected_Key_Is_Malformed(
        DrnTestContextUnit services, string rawQuery, string expected)
    {
        var http = new DefaultHttpContext();
        http.Request.QueryString = new QueryString(rawQuery);
        http.SetEndpoint(new RouteEndpoint(static _ => Task.CompletedTask, RoutePatternFactory.Parse("/reports"), 0,
            new EndpointMetadataCollection(new LogQueryParamsAttribute("ID")), "reports"));
        var log = new ScopedLog(services.GetRequiredService<IAppSettings>(), DiagnosticTestSupport.Sanitizer());
        ScopeContext.InitializeForTest(services, scopedLog: log);

        await HttpScopeMiddleware.CaptureRoutedQueryAsync(http, _ => Task.CompletedTask);

        log.GetLogs()["Request_QueryString"].Should().Be(expected);
        http.Request.QueryString.Value.Should().Be(rawQuery);
    }

    [Theory]
    [DataInlineUnit]
    public async Task LogQueryParams_Should_Ignore_Null_And_Blank_Names(DrnTestContextUnit services)
    {
        new LogQueryParamsAttribute(null!).Names.Should().BeEmpty();
        var attribute = new LogQueryParamsAttribute("", " ", null!, "ID");
        attribute.Names.Should().Equal("ID");

        var http = new DefaultHttpContext();
        http.Request.QueryString = new QueryString("?=secret&id=42&code=private");
        http.SetEndpoint(new RouteEndpoint(static _ => Task.CompletedTask, RoutePatternFactory.Parse("/reports"), 0,
            new EndpointMetadataCollection(attribute), "reports"));
        var log = new ScopedLog(services.GetRequiredService<IAppSettings>(), DiagnosticTestSupport.Sanitizer());
        ScopeContext.InitializeForTest(services, scopedLog: log);

        await HttpScopeMiddleware.CaptureRoutedQueryAsync(http, _ => Task.CompletedTask);

        log.GetLogs()["Request_QueryString"].Should().Be("=&id=42&code=");
    }

    [Theory]
    [DataInlineUnit('x', 1024)]
    [DataInlineUnit('é', 512)]
    public async Task Scoped_Query_Should_Limit_Oversized_Input_Before_Parsing(DrnTestContextUnit services, char character, int length)
    {
        const int limit = 1024;
        var http = new DefaultHttpContext();
        http.Request.QueryString = new QueryString("?q=" + new string(character, length));
        var query = Substitute.For<IQueryFeature>();
        http.Features.Set(query);
        var sanitizer = DiagnosticTestSupport.Sanitizer(new DiagnosticLogOptions { MaxFieldBytes = limit });
        var log = new ScopedLog(services.GetRequiredService<IAppSettings>(), sanitizer);
        ScopeContext.InitializeForTest(services, scopedLog: log);

        await HttpScopeMiddleware.CaptureRoutedQueryAsync(http, _ => Task.CompletedTask);

        log.GetLogs()["Request_QueryString"].Should().Be(DiagnosticSanitizer.Limited);
        _ = query.DidNotReceive().Query;
    }

    [Theory]
    [DataInlineUnit("/Api/User/SampleIdentityRegister/ConfirmEmail", "confirmation-route", true)]
    [DataInlineUnit("/Api/User/SampleIdentityRegister/ConfirmEmail", "plain-route", true)]
    [DataInlineUnit("/account/verify", "confirmation-route", true)]
    [DataInlineUnit("/account/verify", "cleared", true)]
    [DataInlineUnit("/account/verify", "no-selected-keys", true)]
    [DataInlineUnit("/account/verify", "unmatched", false)]
    [DataInlineUnit("/account/verify", "method-rejected", false)]
    public async Task Scoped_Query_Capture_Should_Follow_The_Selected_Endpoint(
        DrnTestContextUnit services, string path, string endpointKind, bool expectQuery)
    {
        const string query = "userId=test&code=synthetic-proof&changedEmail=fixture%40example.org";
        var context = new DefaultHttpContext();
        context.Request.PathBase = "/gateway";
        context.Request.Path = path;
        context.Request.QueryString = new QueryString("?" + query);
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
                    EndpointMetadataCollection.Empty, "ordinary route"),
                "cleared" => new RouteEndpoint(static _ => Task.CompletedTask, RoutePatternFactory.Parse(path), 0,
                    new EndpointMetadataCollection(new LogQueryParamsAttribute("code"), new LogQueryParamsAttribute()), "cleared allowlist"),
                "no-selected-keys" => new RouteEndpoint(static _ => Task.CompletedTask, RoutePatternFactory.Parse(path), 0,
                    new EndpointMetadataCollection(new LogQueryParamsAttribute("page")), "pagination"),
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

        var logs = log.GetLogs();
        logs["Request_QueryString"].Should().Be("userId=&code=&changedEmail=");
        var exceptionUrl = HttpScopeMiddleware.GetDiagnosticUrl(context.Request, DiagnosticTestSupport.Sanitizer());
        exceptionUrl.Should().Be("/gateway" + path + (expectQuery ? "?" + query : ""));
        logs["Request_Path"].Should().Be("/gateway" + path);
        context.Request.Query["code"].ToString().Should().Be("synthetic-proof");
    }

    [Theory]
    [DataInlineUnit("sensitive-route", false)]
    [DataInlineUnit("identity-route", false)]
    [DataInlineUnit("method-rejected-with-allowlist", true)]
    public async Task Sensitive_Endpoints_Should_Omit_Query_And_NonRoute_Endpoints_Should_Strip_Values(
        DrnTestContextUnit services, string endpointKind, bool expectQueryNames)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/Api/User/Login";
        context.Request.QueryString = new QueryString("?code=secret-code&id=private-query-id");
        var settings = services.GetRequiredService<IAppSettings>();
        var log = new ScopedLog(settings, DiagnosticTestSupport.Sanitizer());
        var middleware = new HttpScopeMiddleware(http =>
        {
            Endpoint endpoint = endpointKind switch
            {
                "sensitive-route" => new RouteEndpoint(static _ => Task.CompletedTask, RoutePatternFactory.Parse("/Api/User/Login"), 0,
                    new EndpointMetadataCollection(new SensitiveRequestBodyAttribute(), new LogQueryParamsAttribute("id")), "sensitive"),
                "identity-route" => new RouteEndpoint(static _ => Task.CompletedTask, RoutePatternFactory.Parse("/Api/User/Login"), 0,
                    new EndpointMetadataCollection(new IdentityRequestAttribute(), new LogQueryParamsAttribute("id")), "identity"),
                "method-rejected-with-allowlist" => new Endpoint(static _ => Task.CompletedTask,
                    new EndpointMetadataCollection(new LogQueryParamsAttribute("id")), "405 HTTP Method Not Supported"),
                _ => throw new ArgumentOutOfRangeException(nameof(endpointKind), endpointKind, null)
            };
            http.SetEndpoint(endpoint);
            return HttpScopeMiddleware.CaptureRoutedQueryAsync(http, _ => Task.CompletedTask);
        });

        await middleware.InvokeAsync(context, log, Substitute.For<IScopedUser>(), services,
            Substitute.For<ILogger<HttpScopeMiddleware>>(), settings, Substitute.For<IDrnExceptionHandler>());

        var logs = log.GetLogs();
        if (expectQueryNames)
            logs["Request_QueryString"].Should().Be("code=&id=");
        else
            logs.Should().NotContainKey("Request_QueryString");
        HttpScopeMiddleware.GetDiagnosticUrl(context.Request, DiagnosticTestSupport.Sanitizer()).Should().Be("/Api/User/Login");
        log.ToString().Should().NotContain("secret-code").And.NotContain("private-query-id");
    }

    [Theory]
    [DataInlineUnit]
    public async Task Unhandled_Smtp_Delivery_Failure_Should_Use_Standard_Exception_Diagnostics(DrnTestContextUnit services)
    {
        var context = new DefaultHttpContext();
        context.Request.Protocol = "HTTP/1.1";
        context.Request.Path = "/Api/User/SampleIdentityRegister/Register";
        var settings = services.GetRequiredService<IAppSettings>();
        var log = new ScopedLog(settings, DiagnosticTestSupport.Sanitizer());
        var exceptionHandler = Substitute.For<IDrnExceptionHandler>();
        var failure = new SmtpDeliveryException(SmtpDeliveryStage.Send);
        var middleware = new HttpScopeMiddleware(_ => Task.FromException(failure));

        await middleware.InvokeAsync(context, log, Substitute.For<IScopedUser>(), services,
            Substitute.For<ILogger<HttpScopeMiddleware>>(), settings, exceptionHandler);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        log.HasException.Should().BeTrue();
        log.GetLogs().Should().NotContainKey("SmtpDeliveryStage");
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
