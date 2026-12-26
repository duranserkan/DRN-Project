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
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Sample.Hosted.Controllers.User;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class IdentityConfirmationEndpointTests
{
    [Theory]
    [DataInline(true)]
    [DataInline(false)]
    public async Task Email_Change_Should_Accept_An_Anonymous_Preview_But_Reject_A_Different_User_Token(DrnTestContext context, bool razorPage)
    {
        var clock = new MfaTestClock();
        using var client = await clock.CreateClientAsync<SampleProgram>(context);
        using var scope = context.ApplicationContext.GetCreatedApplication<SampleProgram>()!.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, credentials, key) = await PageTestHelper.CreateMfaUserAsync(users);
        var destination = CredentialsProvider.GenerateCredentials().EmailAddress;
        var token = await users.GenerateChangeEmailTokenAsync(user, destination);
        var route = razorPage ? Get.Page.User.ConfirmEmail : Get.Endpoint.User.Identity.RegisterController.ConfirmEmail.RoutePattern!;
        var fields = new Dictionary<string, string?>
        {
            ["userId"] = user.Id, ["code"] = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token)), ["changedEmail"] = destination
        };
        var link = route + QueryString.Create(fields);
        // The external navigation omits the Strict application cookie. The form POST includes it.
        var cancellationToken = TestContext.Current.CancellationToken;
        using var preview = await client.GetAsync(link, cancellationToken);
        preview.StatusCode.Should().Be(HttpStatusCode.OK);
        preview.Headers.CacheControl!.NoStore.Should().BeTrue();
        preview.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
        var anonymousToken = PageTestHelper.ReadAntiforgeryToken(await preview.Content.ReadAsStringAsync(cancellationToken));
        var (_, other, otherKey) = await PageTestHelper.CreateMfaUserAsync(users);
        await LoginAsync(client, other, clock.Next(otherKey));
        var otherToken = await PageTestHelper.GetAntiforgeryTokenAsync(client, link);
        await LoginAsync(client, credentials, clock.Next(key));
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");

        foreach (var invalid in new[] { "", otherToken })
        {
            fields["__RequestVerificationToken"] = invalid;
            using var form = new FormUrlEncodedContent(fields);
            using var rejected = await client.PostAsync(route, form, cancellationToken);
            rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            rejected.Headers.CacheControl!.NoStore.Should().BeTrue();
            rejected.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
            var response = await rejected.Content.ReadAsStringAsync(cancellationToken);
            response.Contains(fields["code"]!, StringComparison.Ordinal).Should().BeFalse();
        }

        fields["__RequestVerificationToken"] = anonymousToken;
        using var valid = new FormUrlEncodedContent(fields);
        using var confirmed = await client.PostAsync(route, valid, cancellationToken);
        confirmed.Headers.CacheControl!.NoStore.Should().BeTrue();
        confirmed.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await users.FindByEmailAsync(destination))!.Id.Should().Be(user.Id);

        static async Task LoginAsync(HttpClient browser, TestUserCredentials account, string code)
        {
            using var login = await browser.PostAsJsonAsync(Get.Endpoint.User.Identity.LoginController.Login.RoutePattern + "?useCookies=true",
                new LoginRequest { Email = account.EmailAddress, Password = account.Password, TwoFactorCode = code },
                TestContext.Current.CancellationToken);
            login.EnsureSuccessStatusCode();
        }
    }

    [Theory]
    [DataInline]
    public async Task Confirmation_Should_Redirect_To_The_Configured_Local_Destination_Without_Forwarding_Credentials(DrnTestContext context)
    {
        const string destination = "/confirmed";
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            PageTestHelper.AddStubEmailSender(services);
            services.PostConfigure<DrnPageOptions>(options => options.Confirmation.SuccessRedirectUrl = destination);
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        var user = new SampleUser { Email = email, UserName = email };
        (await users.CreateAsync(user)).Succeeded.Should().BeTrue();
        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        var link = Get.Page.User.ConfirmEmail + QueryString.Create(new Dictionary<string, string?>
        {
            ["userId"] = user.Id, ["code"] = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token))
        });

        using var confirmed = await PageTestHelper.ConfirmEmailAsync(client, link, browser: true);

        confirmed.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        confirmed.Headers.Location!.OriginalString.Should().Be(destination);
        confirmed.Headers.CacheControl!.NoStore.Should().BeTrue();
        confirmed.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
        using var verify = application.Services.CreateScope();
        var persisted = await verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>().FindByIdAsync(user.Id);
        persisted!.EmailConfirmed.Should().BeTrue();
    }

    [Theory]
    [DataInline]
    public async Task Confirmation_Result_Should_Reject_Direct_Requests_Before_Antiforgery_Validation(DrnTestContext context)
    {
        var application = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<SampleProgram>();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        var page = application.Services.GetRequiredService<IOptions<DrnPageOptions>>().Value.Confirmation.ResultPage;
        page.Should().NotBeNullOrWhiteSpace();
        var path = application.Services.GetRequiredService<LinkGenerator>().GetPathByPage(page!);
        path.Should().NotBeNullOrWhiteSpace();
        var cancellationToken = TestContext.Current.CancellationToken;
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Options, HttpMethod.Post })
        {
            using var direct = new HttpRequestMessage(method, path);
            using var response = await client.SendAsync(direct, cancellationToken);
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Login);
        using var posted = await PageTestHelper.PostFormAsync(client, path!, [], token);
        posted.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [DataInline(true)]
    [DataInline(false)]
    public async Task Invalid_Confirmation_Should_Return_Safe_Problem_Details(DrnTestContext context, bool customResultPage)
    {
        const string pathBase = "/gateway";
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<IStartupFilter>(new PathBaseStartupFilter(pathBase));
            if (!customResultPage)
                services.PostConfigure<DrnPageOptions>(options => options.Confirmation.ResultPage = null);
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        var route = pathBase + "/" + Get.Endpoint.User.Identity.RegisterController.ConfirmEmail.RoutePattern!.TrimStart('/');
        using var apiRequest = new HttpRequestMessage(HttpMethod.Get, route + "?code=unused-code");
        apiRequest.Headers.Accept.ParseAdd("application/problem+json");
        using var invalid = await client.SendAsync(apiRequest, TestContext.Current.CancellationToken);
        using var problem = await ProblemDetailsAssertions.ReadProblemAsync(invalid, 400);
        problem.RootElement.TryGetProperty("errors", out _).Should().BeTrue();
        if (customResultPage) return;

        var unknownUser = Guid.NewGuid().ToString();
        await AssertProblemAsync("?code=unused-code", HttpStatusCode.BadRequest);
        await AssertProblemAsync($"?userId={unknownUser}&code=unused-code", HttpStatusCode.Unauthorized);
        await AssertProblemAsync("?code=unused-code&changedEmail=", HttpStatusCode.BadRequest);
        await AssertProblemAsync($"?userId={unknownUser}&code=unused-code&changedEmail=", HttpStatusCode.Unauthorized);
        await AssertProblemAsync($"?userId={unknownUser}&code=unused-code&changedEmail=probe%40example.com", HttpStatusCode.Unauthorized);

        async Task AssertProblemAsync(string query, HttpStatusCode status)
        {
            using var response = await PageTestHelper.ConfirmEmailAsync(client, route + query, browser: true);
            response.StatusCode.Should().Be(status);
            response.Headers.CacheControl!.NoStore.Should().BeTrue();
            response.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
            using var errorProblem = await ProblemDetailsAssertions.ReadProblemAsync(response, (int)status);
            errorProblem.RootElement.GetRawText().Should().NotContain("unused-code").And.NotContain("probe@example.com");
        }
    }

    [Theory]
    [DataInline]
    public async Task Method_Rejection_On_Renamed_Confirmation_Route_Should_Omit_Query_Values(DrnTestContext context)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
            services.Configure<MvcOptions>(options => options.Conventions.Add(new RenameConfirmationRoute()))));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var scope = application.Services.CreateScope();
        var services = scope.ServiceProvider;
        var log = services.GetRequiredService<IScopedLog>();
        var mfa = AuthenticationClaimConfig.Default.Mfa;

        var response = await application.Server.SendAsync(http =>
        {
            http.RequestServices = services;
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

        using var client = application.CreateClient();
        var preview = await client.GetStringAsync("/account/verify?userId=fixture&code=fixture");
        preview.Should().Contain("action=\"/account/apply\"");
    }

    private sealed class RenameConfirmationRoute : IActionModelConvention
    {
        public void Apply(ActionModel action)
        {
            if (action.Controller.ControllerType.AsType() != typeof(SampleIdentityRegisterController)) return;
            if (action.ActionMethod.Name == nameof(IdentityRegisterControllerBase<SampleUser>.ConfirmEmail))
                action.Selectors.Single().AttributeRouteModel!.Template = "/account/verify";
            else if (action.ActionMethod.Name == nameof(IdentityRegisterControllerBase<SampleUser>.ApplyConfirmation))
                action.Selectors.Single().AttributeRouteModel!.Template = "/account/apply";
        }
    }
}
