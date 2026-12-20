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
using Microsoft.AspNetCore.WebUtilities;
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
        var anonymousToken = await PageTestHelper.GetAntiforgeryTokenAsync(client, link);
        var (_, other, otherKey) = await PageTestHelper.CreateMfaUserAsync(users);
        await LoginAsync(client, other, clock.Next(otherKey));
        var otherToken = await PageTestHelper.GetAntiforgeryTokenAsync(client, link);
        await LoginAsync(client, credentials, clock.Next(key));
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");

        foreach (var invalid in new[] { "", otherToken })
        {
            fields["__RequestVerificationToken"] = invalid;
            using var form = new FormUrlEncodedContent(fields);
            using var rejected = await client.PostAsync(route, form);
            rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await rejected.Content.ReadAsStringAsync()).Should().Contain("request the email change again.");
        }

        fields["__RequestVerificationToken"] = anonymousToken;
        using var valid = new FormUrlEncodedContent(fields);
        using var confirmed = await client.PostAsync(route, valid);
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await users.FindByEmailAsync(destination))!.Id.Should().Be(user.Id);

        static async Task LoginAsync(HttpClient browser, TestUserCredentials account, string code)
        {
            using var login = await browser.PostAsJsonAsync(Get.Endpoint.User.Identity.LoginController.Login.RoutePattern + "?useCookies=true",
                new LoginRequest { Email = account.EmailAddress, Password = account.Password, TwoFactorCode = code });
            login.EnsureSuccessStatusCode();
        }
    }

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
        await PageTestHelper.CreateConfirmedUserAsync(users, confirmed, CredentialsProvider.GenerateCredentials().Password);

        var token = await users.GenerateEmailConfirmationTokenAsync(pending);
        var code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
        var confirmPath = pathBase + Get.Page.User.ConfirmEmail;
        using var expired = await PageTestHelper.ConfirmEmailAsync(client, $"{confirmPath}?userId={pending.Id}&code={code}", browser: true);
        expired.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var resendPath = pathBase + Get.Page.User.ResendConfirmationEmail;
        (await expired.Content.ReadAsStringAsync()).Should().Contain($"href=\"{resendPath}\"");

        using var missingToken = new FormUrlEncodedContent(new Dictionary<string, string> { ["Email"] = email });
        using var rejected = await client.PostAsync(resendPath, missingToken);
        rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var invalid = await PageTestHelper.PostFormAsync(client, resendPath, new() { ["Email"] = "invalid-address" });
        invalid.StatusCode.Should().Be(HttpStatusCode.OK);
        (await invalid.Content.ReadAsStringAsync()).Should().Contain("Enter a valid email address.");

        try
        {
            // The single worker processes both ineligible addresses before reaching the blocked sender.
            foreach (var address in new[] { confirmed, $"missing-{Guid.NewGuid():N}@example.com", email })
            {
                using var submitted = await PageTestHelper.PostFormAsync(client, resendPath, new() { ["Email"] = address })
                    .WaitAsync(TimeSpan.FromSeconds(10));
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
        await sender.DidNotReceiveWithAnyArgs().SendPasswordResetCodeAsync(default!, default!, default!);
    }

    [Theory]
    [DataInline]
    public async Task Resend_Should_Resume_Password_Setup_And_Share_The_Recovery_Cooldown(DrnTestContext context)
    {
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sender.SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), Arg.Any<string>(), Arg.Any<string>()).Returns(_ =>
        {
            delivered.TrySetResult();
            return Task.CompletedTask;
        });
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
            PageTestHelper.AddStubEmailSender(services, sender)));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        (await users.CreateAsync(new SampleUser { Email = email, UserName = email, EmailConfirmed = true })).Succeeded.Should().BeTrue();
        var resend = Get.Page.User.ResendConfirmationEmail;
        using var submitted = await PageTestHelper.PostFormAsync(client, resend, new() { ["Email"] = email.ToUpperInvariant() });
        submitted.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        (await client.GetStringAsync(resend)).Should().Contain("password setup link").And.NotContain(email);
        await delivered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        using var recovery = await PageTestHelper.PostFormAsync(client, Get.Page.User.ForgotPassword, new() { ["Email"] = email });
        recovery.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        await PageTestHelper.DrainRegistrationEmailWorkerAsync(application.Services);
        await sender.Received(1).SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), email, Arg.Any<string>());
        await sender.DidNotReceiveWithAnyArgs().SendConfirmationLinkAsync(default!, default!, default!);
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
            using var response = await PageTestHelper.ConfirmEmailAsync(client, route + query, browser: true);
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

        if (!customResultPage)
        {
            var link = $"{pathBase}{Get.Page.User.ConfirmEmail}?userId={unknownUser}&code=unused-code";
            using var registration = await PageTestHelper.ConfirmEmailAsync(client, link, browser: true);
            registration.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await registration.Content.ReadAsStringAsync()).Should().Contain("Request another confirmation email.")
                .And.NotContain("unused-code");

            using var change = await PageTestHelper.ConfirmEmailAsync(client, link + "&changedEmail=probe%40example.com", browser: true);
            change.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await change.Content.ReadAsStringAsync()).Should().Contain("request the email change again.")
                .And.NotContain("Request another confirmation email.").And.NotContain("unused-code").And.NotContain("probe@example.com");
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
