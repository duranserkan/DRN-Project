using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;

namespace DRN.Test.Integration.Tests.Sample.Pages;

public class NotificationShellTests
{
    [Theory]
    [DataInline]
    public async Task Rendered_Owner_Should_Use_Stable_Account_Ids_Only_After_Mfa(DrnTestContext context)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>();
        await context.ContainerContext.BindExternalDependenciesAsync();

        foreach (var (authenticated, completed, userId) in new[]
                 {
                     (false, false, null), (false, false, "account-a"), (true, false, "account-a"),
                     (true, true, null), (true, true, ""), (true, true, " \t"),
                     (true, true, "account-a"), (true, true, "account-b")
                 })
            await VerifyOwnerAsync(application.Services, authenticated, completed, userId);
    }

    private static async Task VerifyOwnerAsync(IServiceProvider provider, bool authenticated, bool completed, string? userId)
    {
        await using var scope = provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var user = Substitute.For<IScopedUser>();
        var identity = new ClaimsIdentity(authenticated ? "Test" : null);
        if (completed) identity.AddClaim(new Claim("amr", "mfa"));
        user.Principal.Returns(new ClaimsPrincipal(identity));
        user.Authenticated.Returns(authenticated);
        user.Id.Returns(userId);
        ScopeContext.InitializeForTest(services, scopedUser: user);
        var engine = services.GetRequiredService<IRazorViewEngine>();
        var expectedOwner = "anonymous";
        if (completed)
            expectedOwner = string.IsNullOrWhiteSpace(userId)
                ? string.Empty
                : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userId)));

        foreach (var traceId in new[] { "first-request", "second-request" })
        {
            var httpContext = new DefaultHttpContext { RequestServices = services, TraceIdentifier = traceId };
            httpContext.Request.PathBase = "/gateway";
            var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());
            var view = engine.GetView(null, "/Pages/Shared/_NotificationShell.cshtml", isMainPage: false);
            view.Success.Should().BeTrue();
            await using var writer = new StringWriter();
            var viewContext = new ViewContext(actionContext, view.View!,
                new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary()),
                new TempDataDictionary(httpContext, services.GetRequiredService<ITempDataProvider>()),
                writer, new HtmlHelperOptions());

            await view.View!.RenderAsync(viewContext);

            writer.ToString().Should().Contain($"data-notification-owner=\"{expectedOwner}\"",
                    "authenticated={0}, userId='{1}', traceId='{2}' must preserve the account boundary",
                    authenticated, userId ?? "<null>", traceId)
                .And.Contain("data-notification-app=\"/gateway/\"");
        }
    }
}
