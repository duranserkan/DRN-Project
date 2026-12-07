using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Logging.Diagnostics;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Hosting;
using Sample.Hosted.Controllers.User;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class IdentityEndpointsIntegrationTests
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
        const string resendPath = pathBase + "/Identity/ResendConfirmationEmail";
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
    [DataInline(false)]
    [DataInline(true)]
    public async Task Invalid_Confirmation_Links_Should_Offer_Browser_Recovery(DrnTestContext context, bool customDestinations)
    {
        const string pathBase = "/gateway";
        var signInPath = Get.Page.User.Login + (customDestinations ? "?from=confirmation" : "");
        var resendPath = "/Identity/ResendConfirmationEmail" + (customDestinations ? "?from=confirmation" : "");
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<IStartupFilter>(new PathBaseStartupFilter(pathBase));
            if (customDestinations)
                services.Configure<IdentityConfirmationOptions>(options =>
                {
                    options.ResendUrl = resendPath;
                    options.SignInUrl = signInPath;
                    options.SuccessRedirectUrl = Get.Page.Root.Home;
                });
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
            response.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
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
    [DataInline(true)]
    [DataInline(false)]
    public async Task Confirmation_Pages_Should_Block_Direct_Result_Access_And_Unsupported_Methods(
        DrnTestContext context, bool resendEnabled)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            if (!resendEnabled)
                services.RemoveAll<ResendRegistrationEmail>();
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        const string resultPath = "/Identity/ConfirmationResult";
        const string resendPath = "/Identity/ResendConfirmationEmail";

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

        using var resendOptions = new HttpRequestMessage(HttpMethod.Options, resendPath);
        using var resendOptionsResponse = await client.SendAsync(resendOptions);
        if (resendEnabled)
        {
            resendOptionsResponse.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
            resendOptionsResponse.Content.Headers.Allow.Should().BeEquivalentTo("GET", "HEAD", "POST");
        }
        else
        {
            using var resendGet = await client.GetAsync(resendPath);
            resendGet.StatusCode.Should().Be(HttpStatusCode.NotFound);
            resendOptionsResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
            using var postResend = new FormUrlEncodedContent(new Dictionary<string, string>
                { ["Email"] = "pending@example.test", ["__RequestVerificationToken"] = token });
            using var resendPost = await client.PostAsync(resendPath, postResend);
            resendPost.StatusCode.Should().Be(HttpStatusCode.NotFound);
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

    [Theory]
    [DataInline(true)]
    [DataInline(false)]
    public async Task Anonymous_Recovery_Should_Return_Empty_Ok_When_A_Custom_Sender_Fails(DrnTestContext context, bool missingAccountResend)
    {
        var deliveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        sender.SendConfirmationLinkAsync(Arg.Any<SampleUser>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(_ =>
            {
                deliveryStarted.TrySetResult();
                return releaseDelivery.Task;
            });
        sender.SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(Task.FromException(new System.Net.Mail.SmtpException("Relay unavailable")));
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services => PageTestHelper.AddStubEmailSender(services, sender)));
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var confirmedEmail = CredentialsProvider.GenerateCredentials().EmailAddress;
        var unconfirmedEmail = CredentialsProvider.GenerateCredentials().EmailAddress;
        (await users.CreateAsync(new SampleUser { UserName = confirmedEmail, Email = confirmedEmail, EmailConfirmed = true })).Succeeded.Should().BeTrue();
        (await users.CreateAsync(new SampleUser { UserName = unconfirmedEmail, Email = unconfirmedEmail, EmailConfirmed = false })).Succeeded.Should().BeTrue();

        var identity = Get.Endpoint.User.Identity;
        try
        {
            foreach (var recipient in new[] { confirmedEmail, unconfirmedEmail, $"missing-{Guid.NewGuid():N}@example.com" })
            {
                var known = recipient == confirmedEmail || recipient == unconfirmedEmail;
                if (known || !missingAccountResend)
                {
                    using var forgot = await client.PostAsJsonAsync(identity.PasswordController.Forgot.RoutePattern!, new ForgotPasswordRequest { Email = recipient });
                    forgot.StatusCode.Should().Be(HttpStatusCode.OK);
                    (await forgot.Content.ReadAsStringAsync()).Should().BeEmpty();
                }
                if (known || missingAccountResend)
                {
                    using var resend = await client.PostAsJsonAsync(identity.RegisterController.ResendConfirmationEmail.RoutePattern!,
                        new ResendConfirmationEmailRequest { Email = recipient }).WaitAsync(TimeSpan.FromSeconds(10));
                    resend.StatusCode.Should().Be(HttpStatusCode.OK);
                    (await resend.Content.ReadAsStringAsync()).Should().BeEmpty();
                }
            }
            await deliveryStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            releaseDelivery.TrySetException(new System.Net.Mail.SmtpException("Relay unavailable"));
        }
        await PageTestHelper.DrainRegistrationEmailWorkerAsync(application.Services);
        await sender.Received(1).SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), confirmedEmail, Arg.Any<string>());
        await sender.DidNotReceive().SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), Arg.Is<string>(address => address != confirmedEmail), Arg.Any<string>());
        await sender.Received(1).SendConfirmationLinkAsync(Arg.Any<SampleUser>(), unconfirmedEmail, Arg.Any<string>());
        await sender.DidNotReceive().SendConfirmationLinkAsync(Arg.Any<SampleUser>(), Arg.Is<string>(address => address != unconfirmedEmail), Arg.Any<string>());
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Password_Endpoints_Should_Allow_Anonymous_Recovery_And_Validate_Requests(
        DrnTestContext context, bool suppressAutomaticValidation)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            services.Configure<ApiBehaviorOptions>(options => options.SuppressModelStateInvalidFilter = suppressAutomaticValidation);
            services.AddControllers().ConfigureApplicationPartManager(parts => parts.FeatureProviders.Add(new PasswordControllerProvider()));
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        var passwordEndpoints = Get.Endpoint.User.Identity.PasswordController;
        var forgotUrl = passwordEndpoints.Forgot.RoutePattern!;
        var resetUrl = passwordEndpoints.Reset.RoutePattern!;

        using var forgotResponse = await client.PostAsJsonAsync(forgotUrl, new ForgotPasswordRequest
        {
            Email = $"missing-{Guid.NewGuid():N}@example.com"
        });
        forgotResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        using var invalidForgotContent = new StringContent("{}", Encoding.UTF8, "application/json");
        using var invalidForgotResponse = await client.PostAsync(forgotUrl, invalidForgotContent);
        using var invalidForgotProblem = await ProblemDetailsAssertions.ReadProblemAsync(invalidForgotResponse, 400);
        invalidForgotProblem.RootElement.TryGetProperty("errors", out _).Should().BeTrue();

        using var invalidResetContent = new StringContent("{}", Encoding.UTF8, "application/json");
        using var invalidResetResponse = await client.PostAsync(resetUrl, invalidResetContent);
        using var invalidResetProblem = await ProblemDetailsAssertions.ReadProblemAsync(invalidResetResponse, 400);
        invalidResetProblem.RootElement.GetProperty("errors").EnumerateObject().Should().NotBeEmpty();

        using var resetResponse = await client.PostAsJsonAsync(resetUrl, new ResetPasswordRequest
        {
            Email = $"missing-{Guid.NewGuid():N}@example.com",
            ResetCode = "invalid-code",
            NewPassword = CredentialsProvider.Credentials.Password
        });
        using var resetProblem = await ProblemDetailsAssertions.ReadProblemAsync(resetResponse, 400);
        resetProblem.RootElement.GetProperty("errors").TryGetProperty("InvalidToken", out _).Should().BeTrue();

        using var protectedResponse = await client.GetAsync("/Api/PasswordProbe/Protected");
        protectedResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [DataInline]
    public async Task Enrolled_Account_Without_A_Usable_Factor_Should_Not_Receive_A_Password_Only_Session(DrnTestContext context)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
            services.PostConfigure<IdentityOptions>(options => options.Tokens.ProviderMap.Remove(TokenOptions.DefaultEmailProvider))));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var credentials = CredentialsProvider.GenerateCredentials();
        var user = new SampleUser { UserName = credentials.EmailAddress, Email = credentials.EmailAddress, EmailConfirmed = true };
        (await users.CreateAsync(user, credentials.Password)).Succeeded.Should().BeTrue();
        (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();
        (await users.GetValidTwoFactorProvidersAsync(user)).Should().BeEmpty();

        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Login);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Email"] = credentials.EmailAddress,
            ["Input.Password"] = credentials.Password,
            ["__RequestVerificationToken"] = token
        });
        using var browserLogin = await client.PostAsync(Get.Page.User.Login, form);
        browserLogin.StatusCode.Should().Be(HttpStatusCode.OK);
        (await browserLogin.Content.ReadAsStringAsync()).Should().Contain("Invalid login attempt.");
        using var logout = await client.GetAsync(Get.Page.User.Logout);
        logout.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        logout.Headers.Location!.OriginalString.Should().Be(Get.Page.Root.Root);

        using var apiLogin = await client.PostAsJsonAsync(Get.Endpoint.User.Identity.LoginController.Login.RoutePattern!,
            new LoginRequest { Email = credentials.EmailAddress, Password = credentials.Password });
        apiLogin.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [DataInline(true)]
    [DataInline(false)]
    public async Task Cookie_Login_Should_Honor_Remembered_Clients_Only_Without_Global_Mfa(
        DrnTestContext context, bool enforceMfa)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services =>
            {
                if (!enforceMfa)
                    services.PostConfigure<AuthorizationOptions>(options =>
                        options.DefaultPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
            }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, credentials, authenticatorKey) = await PageTestHelper.CreateMfaUserAsync(manager);
        using (var issuanceScope = application.Services.CreateScope())
        {
            var signIn = issuanceScope.ServiceProvider.GetRequiredService<SignInManager<SampleUser>>();
            signIn.Context = new DefaultHttpContext { RequestServices = issuanceScope.ServiceProvider };
            await signIn.RememberTwoFactorClientAsync(user);
            signIn.Context.Response.Headers.ContainsKey("Set-Cookie").Should().Be(!enforceMfa);
        }
        await PageTestHelper.AddRememberedClientCookieAsync(client, scope.ServiceProvider, user);
        var loginUrl = $"{Get.Endpoint.User.Identity.LoginController.Login.RoutePattern!}?useCookies=true";

        using var rememberedLogin = await client.PostAsJsonAsync(loginUrl, new LoginRequest
        {
            Email = credentials.EmailAddress,
            Password = credentials.Password
        });
        if (!enforceMfa)
        {
            rememberedLogin.StatusCode.Should().Be(HttpStatusCode.OK);
            return;
        }

        rememberedLogin.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var mfaLogin = await client.PostAsJsonAsync(loginUrl, new LoginRequest
        {
            Email = credentials.EmailAddress,
            Password = credentials.Password,
            TwoFactorCode = TotpUtils.GenerateTotpCode(authenticatorKey)
        });
        mfaLogin.StatusCode.Should().Be(HttpStatusCode.OK);
        if (mfaLogin.Headers.TryGetValues("Set-Cookie", out var setCookies))
            string.Join(";", setCookies).Should().NotContain(IdentityConstants.TwoFactorRememberMeScheme);

        using var secondLoginWithoutCode = await client.PostAsJsonAsync(loginUrl, new LoginRequest
        {
            Email = credentials.EmailAddress,
            Password = credentials.Password
        });
        secondLoginWithoutCode.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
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

    [Route("Api/PasswordProbe")]
    public sealed class PasswordProbeController : IdentityPasswordControllerBase<SampleUser>
    {
        [Authorize(Policy = AuthPolicy.Mfa)]
        [HttpGet("Protected")]
        public IActionResult Protected() => Ok();
    }

    private sealed class PasswordControllerProvider : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature) =>
            feature.Controllers.Add(typeof(PasswordProbeController).GetTypeInfo());
    }
}
