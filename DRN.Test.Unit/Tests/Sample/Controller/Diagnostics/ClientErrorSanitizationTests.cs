using DRN.Framework.Hosting.Controllers;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Logging.Diagnostics;
using DRN.Framework.Utils.Scope;
using Sample.Hosted.Controllers.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;

namespace DRN.Test.Unit.Tests.Sample.Controller.Diagnostics;

public class ClientErrorSanitizationTests
{
    [Theory]
    [DataInlineUnit("user-action", "user-action")]
    [DataInlineUnit("app.js", "app.js")]
    [DataInlineUnit("https://user:credential@cdn.example.test:8443/token/source-path?token=source-query", "https://cdn.example.test:8443/")]
    [DataInlineUnit("app.js?token=source-query", "[redacted]")]
    public void Typed_Reports_Should_Project_Url_Fields_And_Preserve_Text(DrnTestContextUnit services, string source, string expectedSource)
    {
        var user = Substitute.For<IScopedUser>();
        user.Id.Returns("user-id");
        var log = new ScopedLog(services.GetRequiredService<IAppSettings>());
        ScopeContext.InitializeForTest(services, scopedLog: log, scopedUser: user);
        var controller = CreateController(log);
        var payload = new ClientErrorPayload
        {
            ClientErrorId = new string('a', 32),
            Message = "Save failed at https://example.test/?token=message-probe",
            Source = source,
            Stack = "Service.Save\nhttps://example.test/token/stack-probe",
            Url = "https://example.test:8443/token/page-path?token=page-query#page-fragment",
            DiagnosticLimited = true
        };

        controller.Report(payload).Should().BeOfType<OkResult>();

        log.ToString().Should().NotContain("page-path").And.NotContain("page-query").And.NotContain("page-fragment")
            .And.NotContain("source-path").And.NotContain("source-query").And.NotContain("credential");
        log.GetLogs()["ClientError.Message"].Should().Be(payload.Message);
        log.GetLogs()["ClientError.ClientErrorId"].Should().Be(payload.ClientErrorId);
        log.GetLogs()["ClientError.DiagnosticLimited"].Should().Be(true);
        log.GetLogs()["ClientError.Stack"].Should().Be(payload.Stack);
        log.GetLogs()["ClientError.Source"].Should().Be(expectedSource);
        log.GetLogs()["ClientError.Url"].Should().Be("https://example.test:8443/");
    }

    [Theory]
    [DataInlineUnit("https", "example.test:8443", "same-origin", "https://example.test:8443", true)]
    [DataInlineUnit("https", "example.test:443", "same-origin", "https://example.test", true)]
    [DataInlineUnit("http", "example.test:80", "same-origin", "http://example.test", true)]
    [DataInlineUnit("https", "example.test:8443", "cross-site", "https://example.test:8443", false)]
    [DataInlineUnit("https", "example.test:8443", "same-origin", "https://example.test", false)]
    [DataInlineUnit("https", "example.test:8443", "same-origin", "https://other.test:8443", false)]
    [DataInlineUnit("https", "example.test:443", "same-origin", "https://example.test/", false)]
    [DataInlineUnit("https", "", "same-origin", "https://", false)]
    public void Reports_Should_Reject_Foreign_Origins_Before_Logging(
        DrnTestContextUnit services, string scheme, string host, string site, string origin, bool accepted)
    {
        var user = Substitute.For<IScopedUser>();
        user.Id.Returns("user-id");
        var log = new ScopedLog(services.GetRequiredService<IAppSettings>());
        ScopeContext.InitializeForTest(services, scopedLog: log, scopedUser: user);
        var controller = CreateController(log, scheme, host);
        controller.Request.Headers["Sec-Fetch-Site"] = site;
        controller.Request.Headers.Origin = origin;

        var result = controller.Report(new ClientErrorPayload { Message = "test report" });

        if (accepted) result.Should().BeOfType<OkResult>();
        else result.Should().BeOfType<ForbidResult>();
        log.GetLogs().ContainsKey("ClientError.Message").Should().Be(accepted);
    }

    [Theory]
    [DataInlineUnit("empty-site")]
    [DataInlineUnit("empty-origin")]
    [DataInlineUnit("repeated-site")]
    [DataInlineUnit("repeated-origin")]
    public void Reports_Should_Reject_Empty_And_Repeated_Origin_Headers_Before_Logging(DrnTestContextUnit services, string scenario)
    {
        var user = Substitute.For<IScopedUser>();
        user.Id.Returns("user-id");
        var log = new ScopedLog(services.GetRequiredService<IAppSettings>());
        ScopeContext.InitializeForTest(services, scopedLog: log, scopedUser: user);
        var controller = CreateController(log);
        switch (scenario)
        {
            case "empty-site":
                controller.Request.Headers["Sec-Fetch-Site"] = string.Empty;
                break;
            case "empty-origin":
                controller.Request.Headers.Origin = string.Empty;
                break;
            case "repeated-site":
                controller.Request.Headers["Sec-Fetch-Site"] = new StringValues(["same-origin", "same-origin"]);
                break;
            case "repeated-origin":
                controller.Request.Headers.Origin = new StringValues(["https://example.test:8443", "https://example.test:8443"]);
                break;
        }

        var result = controller.Report(new ClientErrorPayload { Message = "test report" });

        result.Should().BeOfType<ForbidResult>();
        log.GetLogs().ContainsKey("ClientError.Message").Should().BeFalse();
    }

    private static ClientErrorController CreateController(ScopedLog log, string scheme = "https", string host = "example.test:8443")
    {
        var http = new DefaultHttpContext();
        http.Request.Scheme = scheme;
        http.Request.Host = string.IsNullOrEmpty(host) ? default : new HostString(host);
        return new ClientErrorController(log, log.Sanitizer) { ControllerContext = new ControllerContext { HttpContext = http } };
    }
}
