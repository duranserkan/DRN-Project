using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler.Utils;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Sample.Pages.User;

public partial class PasswordRecoveryPageTests
{
    [Theory]
    [DataInline]
    public async Task Login_Link_Should_Recover_Password_And_Preserve_Authenticator_SignIn(DrnTestContext context)
    {
        const string pathBase = "/gateway";
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var deliveredCode = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSender = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sender.SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), Arg.Any<string>(), Arg.Any<string>()).Returns(call =>
        {
            deliveredCode.TrySetResult(call.ArgAt<string>(2));
            return releaseSender.Task;
        });
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            PageTestHelper.AddStubEmailSender(services, sender);
            services.AddSingleton<IStartupFilter>(new PathBaseStartupFilter(pathBase));
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (_, credentials, authenticatorKey) = await PageTestHelper.CreateMfaUserAsync(users);

        var loginPath = pathBase + Get.Page.User.Login;
        var forgotPath = ReadLink(await client.GetStringAsync(loginPath), "Forgot password?");
        forgotPath.Should().Be(pathBase + Get.Page.User.ForgotPassword);
        string receipt;
        try
        {
            using var forgot = await SubmitRecoveryFormAsync(client, forgotPath, new() { ["Email"] = credentials.EmailAddress })
                .WaitAsync(TimeSpan.FromSeconds(10));
            forgot.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            forgot.Headers.Location!.OriginalString.Should().Be(forgotPath);
            receipt = await client.GetStringAsync(forgot.Headers.Location);
        }
        finally { releaseSender.TrySetResult(); }
        var resetPath = pathBase + Get.Page.User.ResetPassword;
        receipt.Should().Contain("password reset link").And.NotContain(resetPath);
        var code = WebUtility.HtmlDecode(await deliveredCode.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        var ticket = PasswordResetLink.CreateTicket<SampleUser>(scope.ServiceProvider, credentials.EmailAddress, code);
        var resetLink = $"{resetPath}?ticket={ticket}";
        using var preview = await client.GetAsync(resetLink);
        preview.StatusCode.Should().Be(HttpStatusCode.OK);
        preview.Headers.CacheControl!.NoStore.Should().BeTrue();
        preview.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
        var html = await preview.Content.ReadAsStringAsync();
        html.Contains($"action=\"{resetPath}\"", StringComparison.Ordinal).Should().BeTrue();
        html.Contains($"value=\"{ticket}\"", StringComparison.Ordinal).Should().BeTrue();
        html.Contains(code, StringComparison.Ordinal).Should().BeFalse();
        html.Contains("name=\"Input.Email\"", StringComparison.Ordinal).Should().BeFalse();
        html.Contains("name=\"Input.ResetCode\"", StringComparison.Ordinal).Should().BeFalse();
        html.Contains("aria-describedby=\"password-requirements password-error\"", StringComparison.Ordinal).Should().BeTrue();
        html.Contains("<script", StringComparison.OrdinalIgnoreCase).Should().BeFalse();
        var token = PageTestHelper.ReadAntiforgeryToken(html);
        var newPassword = CredentialsProvider.GenerateCredentials().Password;
        var fields = new Dictionary<string, string>
        {
            ["Input.Ticket"] = ticket,
            ["Input.NewPassword"] = newPassword, ["Input.ConfirmPassword"] = credentials.Password
        };
        using var mismatch = await SubmitResetAsync();
        mismatch.StatusCode.Should().Be(HttpStatusCode.OK);
        var errorPage = WebUtility.HtmlDecode(await mismatch.Content.ReadAsStringAsync());
        errorPage.Should().Contain("The passwords do not match.");
        errorPage.Should().MatchRegex("""<input\b(?=[^>]*\bname="Input\.ConfirmPassword")(?=[^>]*\baria-invalid="true")[^>]*>""");
        errorPage.Should().NotMatchRegex("""<input\b(?=[^>]*\bname="Input\.NewPassword")(?=[^>]*\baria-invalid="true")[^>]*>""");
        errorPage.Contains($"value=\"{ticket}\"", StringComparison.Ordinal).Should().BeTrue();
        errorPage.Contains(code, StringComparison.Ordinal).Should().BeFalse();
        errorPage.Contains(newPassword, StringComparison.Ordinal).Should().BeFalse();
        errorPage.Contains(credentials.Password, StringComparison.Ordinal).Should().BeFalse();

        fields["Input.NewPassword"] = fields["Input.ConfirmPassword"] = "weak";
        using var weak = await SubmitResetAsync();
        weak.StatusCode.Should().Be(HttpStatusCode.OK);
        var policyErrorPage = await weak.Content.ReadAsStringAsync();
        policyErrorPage.Should().MatchRegex("""<input\b(?=[^>]*\bname="Input\.NewPassword")(?=[^>]*\baria-invalid="true")[^>]*>""");
        policyErrorPage.Should().NotMatchRegex("""<input\b(?=[^>]*\bname="Input\.ConfirmPassword")(?=[^>]*\baria-invalid="true")[^>]*>""");
        fields["Input.NewPassword"] = fields["Input.ConfirmPassword"] = newPassword;
        fields["Input.Ticket"] = "invalid-ticket";
        using var invalid = await SubmitResetAsync();
        invalid.StatusCode.Should().Be(HttpStatusCode.OK);
        var tokenErrorPage = await invalid.Content.ReadAsStringAsync();
        tokenErrorPage.Should().Contain("Request a new password link").And.NotContain("invalid-ticket").And.NotContain("<form");
        fields["Input.Ticket"] = ticket;
        using var reset = await SubmitResetAsync();
        reset.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        reset.Headers.Location!.OriginalString.Should().Be(loginPath);
        const string confirmation = "Password saved. Log in with your new password.";
        (await client.GetStringAsync(loginPath)).Should().Contain(confirmation);
        (await client.GetStringAsync(loginPath)).Should().NotContain(confirmation);
        using var replay = await SubmitResetAsync();
        replay.StatusCode.Should().Be(HttpStatusCode.OK);
        (await replay.Content.ReadAsStringAsync()).Should().Contain("Request a new password link").And.NotContain("<form");
        (await client.GetStringAsync(resetLink)).Should().Contain("Request a new password link").And.NotContain("<form");

        var loginToken = await PageTestHelper.GetAntiforgeryTokenAsync(client, loginPath);
        using var oldLogin = await PostPasswordAsync(credentials.Password);
        oldLogin.StatusCode.Should().Be(HttpStatusCode.OK);
        (await oldLogin.Content.ReadAsStringAsync()).Should().Contain("Invalid login attempt.");
        using var newLogin = await PostPasswordAsync(newPassword);
        newLogin.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        var challenge = newLogin.Headers.Location!.OriginalString;
        challenge.Should().StartWith(pathBase + Get.Page.User.LoginWith2Fa);
        var challengePage = await client.GetStringAsync(challenge);
        var recoveryLink = $"href=\"{pathBase + Get.Page.User.Management.EnableAuthenticator}\"";
        challengePage.Should().Contain($"href=\"{pathBase + Get.Page.User.Logout}\"")
            .And.NotContain(recoveryLink)
            .And.NotContain($"href=\"{pathBase + Get.Page.User.Profile.Details}\"");
        using var signedIn = await PageTestHelper.PostFormAsync(client, challenge, new()
        {
            ["Login2FaModel.TwoFactorCode"] = TotpUtils.GenerateTotpCode(authenticatorKey)
        }, PageTestHelper.ReadAntiforgeryToken(challengePage));
        signedIn.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        signedIn.Headers.Location!.OriginalString.Should().Be(pathBase + Get.Page.Root.Home);
        using var profile = await client.GetAsync(pathBase + Get.Page.User.Profile.Details);
        profile.StatusCode.Should().Be(HttpStatusCode.OK);
        (await profile.Content.ReadAsStringAsync()).Should().Contain(recoveryLink);

        Task<HttpResponseMessage> SubmitResetAsync() => PageTestHelper.PostFormAsync(client, resetPath, fields, token);

        Task<HttpResponseMessage> PostPasswordAsync(string password) =>
            PageTestHelper.PostFormAsync(client, loginPath, new()
            {
                ["Input.Email"] = credentials.EmailAddress, ["Input.Password"] = password
            }, loginToken);
    }

    [Theory]
    [DataInline]
    public async Task Reset_Should_Accept_An_Anonymous_Preview_When_The_Strict_SignIn_Cookie_Returns(DrnTestContext context)
    {
        var clock = new MfaTestClock();
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(clock.Register));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var recipient = await PageTestHelper.CreateMfaUserAsync(users);
        var browserUser = await PageTestHelper.CreateMfaUserAsync(users);
        var code = IdentityApiHelper.EncodeToken(await users.GeneratePasswordResetTokenAsync(recipient.User));
        var ticket = PasswordResetLink.CreateTicket<SampleUser>(scope.ServiceProvider, recipient.Credentials.EmailAddress, code);
        var resetPath = Get.Page.User.ResetPassword;
        var link = $"{resetPath}?ticket={ticket}";
        var password = CredentialsProvider.GenerateCredentials().Password;
        var fields = new Dictionary<string, string>
        {
            ["Input.Ticket"] = ticket, ["Input.NewPassword"] = password, ["Input.ConfirmPassword"] = password
        };

        // Keep the antiforgery cookie while simulating the return of a different account's Strict cookie.
        var anonymousToken = await PageTestHelper.GetAntiforgeryTokenAsync(client, link);
        using var separateBrowser = application.CreateClient(new() { AllowAutoRedirect = false });
        using var missingCookie = await PageTestHelper.PostFormAsync(separateBrowser, resetPath, fields, anonymousToken);
        missingCookie.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await SignInAsync(recipient);
        var otherUserToken = await PageTestHelper.GetAntiforgeryTokenAsync(client, link);
        await SignInAsync(browserUser);

        foreach (var invalid in new[] { string.Empty, otherUserToken })
        {
            using var rejected = await PageTestHelper.PostFormAsync(client, resetPath, fields, invalid);
            rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
        using var ordinaryForm = await PageTestHelper.PostFormAsync(client, Get.Page.User.ForgotPassword,
            new() { ["Email"] = recipient.Credentials.EmailAddress }, anonymousToken);
        ordinaryForm.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var saved = await PageTestHelper.PostFormAsync(client, resetPath, fields, anonymousToken);
        saved.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        saved.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Login);
        using var verification = application.Services.CreateScope();
        var accounts = verification.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var updated = await accounts.FindByIdAsync(recipient.User.Id);
        updated.Should().NotBeNull();
        (await accounts.CheckPasswordAsync(updated!, password)).Should().BeTrue();
        (await client.GetStringAsync(Get.Page.User.Profile.Details)).Should().Contain(browserUser.User.Id);

        async Task SignInAsync(PageTestHelper.MfaUser account)
        {
            using var login = await client.PostAsJsonAsync(Get.Endpoint.User.Identity.LoginController.Login.RoutePattern + "?useCookies=true",
                new LoginRequest
                {
                    Email = account.Credentials.EmailAddress, Password = account.Credentials.Password,
                    TwoFactorCode = clock.Next(account.AuthenticatorKey)
                });
            login.EnsureSuccessStatusCode();
        }
    }

    [Theory]
    [DataInline]
    public async Task Recovery_Should_Acknowledge_All_Addresses_And_Require_Antiforgery_On_Both_Forms(DrnTestContext context)
    {
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
            PageTestHelper.AddStubEmailSender(services, sender)));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var confirmed = CredentialsProvider.GenerateCredentials().EmailAddress;
        var pending = CredentialsProvider.GenerateCredentials().EmailAddress;
        var unknown = CredentialsProvider.GenerateCredentials().EmailAddress;
        (await users.CreateAsync(new SampleUser { Email = confirmed, UserName = confirmed, EmailConfirmed = true })).Succeeded.Should().BeTrue();
        (await users.CreateAsync(new SampleUser { Email = pending, UserName = pending })).Succeeded.Should().BeTrue();

        foreach (var path in new[] { Get.Page.User.ForgotPassword, Get.Page.User.ResetPassword })
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["Email"] = confirmed });
            using var missingToken = await client.PostAsync(path, form);
            missingToken.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using var missingBoundary = new StringContent("malformed", Encoding.UTF8, "multipart/form-data");
            using var malformed = await client.PostAsync(path, missingBoundary);
            malformed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
        foreach (var address in new[] { pending, unknown, confirmed.ToUpperInvariant() })
        {
            using var forgot = await SubmitRecoveryFormAsync(client, Get.Page.User.ForgotPassword, new() { ["Email"] = address });
            forgot.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            forgot.Headers.Location!.OriginalString.Should().Be(Get.Page.User.ForgotPassword);
            var receipt = await client.GetStringAsync(forgot.Headers.Location);
            receipt.Should().Contain("If your account has a confirmed email address, check your inbox for a password reset link.")
                .And.NotContain(address);
            ReadLink(receipt, "Resend confirmation email").Should().Be(Get.Page.User.ResendConfirmationEmail);
        }
        await PageTestHelper.DrainRegistrationEmailWorkerAsync(application.Services);
        await sender.Received(1).SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), confirmed, Arg.Any<string>());
        await sender.DidNotReceive().SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), Arg.Is<string>(address => address != confirmed), Arg.Any<string>());
    }

    [Theory]
    [DataInline]
    public async Task Throttled_Reset_Should_Direct_Users_Back_To_The_Email(DrnTestContext context)
    {
        context.AddToConfiguration("DrnAppFeatures:DrnRateLimit:Disabled", "false");
        context.AddToConfiguration("DrnAppFeatures:DrnRateLimit:IdentityPermitLimit", "1");
        var application = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<SampleProgram>();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        var path = Get.Page.User.ResetPassword;
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Login);
        using var first = await PageTestHelper.PostFormAsync(client, path, [], token);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        using var rejected = await PageTestHelper.PostFormAsync(client, path, new() { ["Input.Ticket"] = "private-ticket" }, token);
        rejected.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        var html = await rejected.Content.ReadAsStringAsync();
        html.Should().Contain("Wait ").And.Contain("reopening the password link in your email")
            .And.NotContain("private-ticket").And.NotContain($"href=\"{path}\"");
    }

    private static async Task<HttpResponseMessage> SubmitRecoveryFormAsync(HttpClient client, string path, Dictionary<string, string> fields)
    {
        var html = await client.GetStringAsync(path);
        html.Should().Contain($"action=\"{path}\"");
        foreach (var name in fields.Keys)
            html.Should().Contain($"name=\"{name}\"");
        return await PageTestHelper.PostFormAsync(client, path, fields, PageTestHelper.ReadAntiforgeryToken(html));
    }

    [Theory]
    [DataInline("/User/ResetPassword")]
    [DataInline("/User/Login")]
    [DataInline("/User/Register")]
    [DataInline("/User/ConfirmEmail")]
    [DataInline("/User/ForgotPassword")]
    [DataInline("/System/Setup")]
    [DataInline("/User/ResendConfirmationEmail")]
    public async Task Identity_Page_Exception_Models_Should_Omit_Forms_And_Queries(DrnTestContext context, string viewPath)
    {
        var application = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<SampleProgram>();
        var accessor = application.Services.GetRequiredService<IEndpointAccessor>();
        var route = accessor.Endpoints.OfType<RouteEndpoint>().First(endpoint =>
            endpoint.Metadata.GetMetadata<PageActionDescriptor>()?.ViewEnginePath == viewPath);
        using var body = new MemoryStream("field=fixture"u8.ToArray());
        using var scope = application.Services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Path = "/" + route.RoutePattern.RawText!.TrimStart('/');
        http.Request.QueryString = new QueryString("?page=1");
        http.Request.Method = HttpMethods.Post;
        http.Request.ContentType = "application/x-www-form-urlencoded";
        http.Request.ContentLength = body.Length;
        http.Request.Body = body;
        var settings = application.Services.GetRequiredService<IAppSettings>();
        RequestBufferingState.TryEnableBuffering(http, settings.Features).IsBuffered.Should().BeFalse();
        (await RequestBufferingState.ReadBodyAsync(http)).Should().Be("[Request body omitted]");
        http.SetEndpoint(route);

        var model = await scope.ServiceProvider.GetRequiredService<IExceptionUtils>().CreateErrorPageModelAsync(http, new InvalidOperationException("failure"));
        model.RequestPath.Should().Be(http.Request.Path.Value);
        model.Query.QueryString.Should().BeEmpty();
        model.Query.Queries.Should().BeEmpty();
        model.RequestBody.Should().NotContain("fixture");
    }

    [Theory]
    [DataInline("/HomeAnonymous", false)]
    [DataInline("/User/ResetPassword", true)]
    public async Task Routed_Page_Should_Control_Text_Body_And_Query_Capture(
        DrnTestContext context, string viewPath, bool sensitive)
    {
        var application = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<SampleProgram>();
        var route = application.Services.GetRequiredService<IEndpointAccessor>().Endpoints.OfType<RouteEndpoint>().First(endpoint =>
            endpoint.Metadata.GetMetadata<PageActionDescriptor>()?.ViewEnginePath == viewPath);
        using var scope = application.Services.CreateScope();
        using var body = new MemoryStream("fixture"u8.ToArray());
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.SetEndpoint(route);
        http.Request.Path = "/" + route.RoutePattern.RawText!.TrimStart('/');
        http.Request.QueryString = new QueryString("?page=1");
        http.Request.Method = HttpMethods.Post;
        http.Request.ContentType = "text/plain";
        http.Request.ContentLength = body.Length;
        http.Request.Body = body;
        var settings = application.Services.GetRequiredService<IAppSettings>();
        RequestBufferingState.TryEnableBuffering(http, settings.Features).IsBuffered.Should().Be(!sensitive);

        var model = await scope.ServiceProvider.GetRequiredService<IExceptionUtils>().CreateErrorPageModelAsync(http, new InvalidOperationException("failure"));
        model.RequestBody.Should().Be(sensitive ? "[Request body omitted]" : "fixture");
        model.Query.QueryString.Should().Be(sensitive ? string.Empty : "?page=1");
        if (sensitive) model.Query.Queries.Should().BeEmpty();
    }

    private static string ReadLink(string html, string label) => WebUtility.HtmlDecode(
        PageLink().Matches(html).Single(match => match.Groups["label"].Value == label).Groups["href"].Value);

    [GeneratedRegex("""<a\b[^>]*\bhref="(?<href>[^"]+)"[^>]*>(?<label>[^<]+)</a>""", RegexOptions.None, 1000)]
    private static partial Regex PageLink();
}
