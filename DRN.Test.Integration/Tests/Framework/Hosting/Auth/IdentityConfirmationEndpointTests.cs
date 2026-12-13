using System.Security.Claims;
using System.Text;
using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Logging.Diagnostics;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.WebUtilities;
using Sample.Hosted.Controllers.User;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class IdentityConfirmationEndpointTests
{
    [Theory]
    [DataInline]
    public async Task Expired_Registration_Links_Should_Lead_To_A_Resend_Form_For_Unconfirmed_Accounts(DrnTestContext context)
    {
        const string pathBase = "/gateway";
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var deliveryStarted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sender.SendConfirmationLinkAsync(Arg.Any<SampleUser>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(call =>
            {
                deliveryStarted.TrySetResult(call.ArgAt<string>(2));
                return releaseDelivery.Task;
            });
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            PageTestHelper.AddStubEmailSender(services, sender);
            services.AddSingleton<IStartupFilter>(new PathBaseStartupFilter(pathBase));
            services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = TimeSpan.Zero);
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        var pending = new SampleUser { Email = email, UserName = email };
        (await users.CreateAsync(pending)).Succeeded.Should().BeTrue();
        var confirmed = CredentialsProvider.GenerateCredentials().EmailAddress;
        (await users.CreateAsync(new SampleUser { Email = confirmed, UserName = confirmed, EmailConfirmed = true })).Succeeded.Should().BeTrue();

        var token = await users.GenerateEmailConfirmationTokenAsync(pending);
        var code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
        var confirmPath = pathBase + "/" + Get.Endpoint.User.Identity.RegisterController.ConfirmEmail.RoutePattern!.TrimStart('/');
        using var expired = await client.GetAsync($"{confirmPath}?userId={pending.Id}&code={code}");
        expired.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var resendPath = pathBase + Get.Page.User.ResendConfirmationEmail;
        (await expired.Content.ReadAsStringAsync()).Should().Contain($"href=\"{resendPath}\"");

        var antiforgery = await PageTestHelper.GetAntiforgeryTokenAsync(client, resendPath);
        using var missingToken = new FormUrlEncodedContent(new Dictionary<string, string> { ["Email"] = email });
        using var rejected = await client.PostAsync(resendPath, missingToken);
        rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var invalid = await SubmitAsync("invalid-address");
        invalid.StatusCode.Should().Be(HttpStatusCode.OK);
        (await invalid.Content.ReadAsStringAsync()).Should().Contain("Enter a valid email address.");

        try
        {
            // The single worker processes both ineligible addresses before reaching the blocked sender.
            foreach (var address in new[] { confirmed, $"missing-{Guid.NewGuid():N}@example.com", email })
            {
                using var submitted = await SubmitAsync(address).WaitAsync(TimeSpan.FromSeconds(10));
                submitted.StatusCode.Should().Be(HttpStatusCode.SeeOther);
                submitted.Headers.Location!.OriginalString.Should().Be(resendPath);
                using var receipt = await client.GetAsync(resendPath);
                (await receipt.Content.ReadAsStringAsync()).Should().Contain("If this address belongs to an account that still needs confirmation")
                    .And.NotContain(address);
            }
            var link = new Uri(WebUtility.HtmlDecode(await deliveryStarted.Task.WaitAsync(TimeSpan.FromSeconds(10))));
            link.GetLeftPart(UriPartial.Authority).Should().Be(client.BaseAddress!.GetLeftPart(UriPartial.Authority));
            link.AbsolutePath.Should().Be(confirmPath);
        }
        finally
        {
            releaseDelivery.TrySetResult();
        }
        await sender.Received(1).SendConfirmationLinkAsync(Arg.Any<SampleUser>(), email, Arg.Any<string>());
        await sender.DidNotReceive().SendConfirmationLinkAsync(Arg.Any<SampleUser>(), Arg.Is<string>(address => address != email), Arg.Any<string>());

        async Task<HttpResponseMessage> SubmitAsync(string address)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                { ["Email"] = address, ["__RequestVerificationToken"] = antiforgery });
            return await client.PostAsync(resendPath, form);
        }
    }

    [Theory]
    [DataInline(true)]
    [DataInline(false)]
    public async Task Invalid_Confirmation_Links_Should_Offer_Browser_Recovery_When_Configured(DrnTestContext context, bool customResultPage)
    {
        const string pathBase = "/gateway";
        var signInPath = Get.Page.User.Login;
        var resendPath = Get.Page.User.ResendConfirmationEmail;
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<IStartupFilter>(new PathBaseStartupFilter(pathBase));
            if (!customResultPage)
                services.PostConfigure<DrnPageOptions>(options => options.Confirmation.ResultPage = null);
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        var route = pathBase + "/" + Get.Endpoint.User.Identity.RegisterController.ConfirmEmail.RoutePattern!.TrimStart('/');
        var unknownUser = Guid.NewGuid().ToString();
        var resendLink = $"href=\"{pathBase}{resendPath}\"";
        foreach (var (query, status, registration) in new[]
                 {
                     ("?code=unused-code", HttpStatusCode.BadRequest, true),
                     ($"?userId={unknownUser}&code=unused-code", HttpStatusCode.Unauthorized, true),
                     ("?code=unused-code&changedEmail=", HttpStatusCode.BadRequest, false),
                     ($"?userId={unknownUser}&code=unused-code&changedEmail=", HttpStatusCode.Unauthorized, false),
                     ($"?userId={unknownUser}&code=unused-code&changedEmail=probe%40example.com", HttpStatusCode.Unauthorized, false)
                 })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, route + query);
            request.Headers.Accept.ParseAdd("text/html");
            using var response = await client.SendAsync(request);
            response.StatusCode.Should().Be(status);
            response.Headers.CacheControl!.NoStore.Should().BeTrue();
            response.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
            if (!customResultPage)
            {
                using var errorProblem = await ProblemDetailsAssertions.ReadProblemAsync(response, (int)status);
                errorProblem.RootElement.GetRawText().Should().NotContain("unused-code").And.NotContain("probe@example.com");
                continue;
            }
            response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
            var html = await response.Content.ReadAsStringAsync();
            html.Should().Contain($"href=\"{pathBase}{signInPath}\"")
                .And.NotContain("unused-code").And.NotContain("probe@example.com");
            if (registration)
                html.Should().Contain(resendLink).And.Contain("Resend confirmation email");
            else
                html.Should().NotContain(resendLink).And.Contain("request the email change again.");
        }

        using var apiRequest = new HttpRequestMessage(HttpMethod.Get, route + "?code=unused-code");
        apiRequest.Headers.Accept.ParseAdd("application/problem+json");
        using var invalid = await client.SendAsync(apiRequest);
        using var problem = await ProblemDetailsAssertions.ReadProblemAsync(invalid, 400);
        problem.RootElement.TryGetProperty("errors", out _).Should().BeTrue();
    }

    [Theory]
    [DataInline]
    public async Task Confirmation_Result_Page_Should_Block_Direct_Access(DrnTestContext context)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>();
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        var resultPath = Get.Page.User.ConfirmationResult;

        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Login);
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Options })
        {
            using var direct = new HttpRequestMessage(method, resultPath);
            using var response = await client.SendAsync(direct);
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        using var postResult = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token });
        using var postedDirect = await client.PostAsync(resultPath, postResult);
        postedDirect.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [DataInline]
    public async Task Method_Rejection_On_Renamed_Confirmation_Route_Should_Omit_Query_Values(DrnTestContext context)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
            services.Configure<MvcOptions>(options => options.Conventions.Add(new RenameConfirmationRoute()))));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var scope = application.Services.CreateScope();
        var log = scope.ServiceProvider.GetRequiredService<IScopedLog>();
        var mfa = AuthenticationClaimConfig.Default.Mfa;

        var response = await application.Server.SendAsync(http =>
        {
            http.RequestServices = scope.ServiceProvider;
            // The synthetic method-rejection endpoint uses the host's fallback MFA policy.
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(mfa.ClaimType, mfa.ClaimValue)], "Test"));
            http.Request.Host = new HostString("localhost");
            http.Request.Method = HttpMethods.Post;
            http.Request.Path = "/account/verify";
            http.Request.QueryString = new QueryString("?code=fixture");
        });
        await using var body = response.Response.Body;

        response.Response.StatusCode.Should().Be(StatusCodes.Status405MethodNotAllowed);
        response.Response.Headers["Referrer-Policy"].ToString().Should().Be("no-referrer");
        response.GetEndpoint().Should().NotBeNull();
        response.Request.QueryString.Value.Should().Be("?code=fixture");
        using var settings = SettingsProvider.Development();
        HttpScopeMiddleware.GetDiagnosticUrl(response.Request, DiagnosticSanitizer.FromSettings(settings)).Should().Be("/account/verify");
        var diagnostics = log.GetLogs();
        diagnostics["Request_Path"].Should().Be("/account/verify");
        diagnostics["Request_QueryString"].Should().Be("code=");
    }

    private sealed class RenameConfirmationRoute : IActionModelConvention
    {
        public void Apply(ActionModel action)
        {
            if (action.ActionMethod.Name == nameof(IdentityRegisterControllerBase<SampleUser>.ConfirmEmail) &&
                action.Controller.ControllerType.AsType() == typeof(SampleIdentityRegisterController))
                action.Selectors.Single().AttributeRouteModel!.Template = "/account/verify";
        }
    }
}
