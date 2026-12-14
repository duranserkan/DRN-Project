using DRN.Framework.Hosting.Controllers;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Logging.Diagnostics;
using DRN.Framework.Utils.Scope;
using Sample.Hosted.Controllers.Diagnostics;
using Microsoft.AspNetCore.Mvc;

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
    [DataInlineUnit("same-origin", "https://example.test:8443", true)]
    [DataInlineUnit("cross-site", "https://example.test:8443", false)]
    [DataInlineUnit("same-origin", "https://example.test", false)]
    [DataInlineUnit("same-origin", "https://other.test:8443", false)]
    public void Reports_Should_Reject_Foreign_Origins_Before_Logging(DrnTestContextUnit services, string site, string origin, bool accepted)
    {
        var user = Substitute.For<IScopedUser>();
        user.Id.Returns("user-id");
        var log = new ScopedLog(services.GetRequiredService<IAppSettings>());
        ScopeContext.InitializeForTest(services, scopedLog: log, scopedUser: user);
        var controller = CreateController(log);
        controller.Request.Headers["Sec-Fetch-Site"] = site;
        controller.Request.Headers.Origin = origin;

        var result = controller.Report(new ClientErrorPayload { Message = "test report" });

        if (accepted) result.Should().BeOfType<OkResult>();
        else result.Should().BeOfType<ForbidResult>();
        log.GetLogs().ContainsKey("ClientError.Message").Should().Be(accepted);
    }

    private static ClientErrorController CreateController(ScopedLog log)
    {
        var http = new DefaultHttpContext();
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("example.test", 8443);
        return new ClientErrorController(log, log.Sanitizer) { ControllerContext = new ControllerContext { HttpContext = http } };
    }
}
