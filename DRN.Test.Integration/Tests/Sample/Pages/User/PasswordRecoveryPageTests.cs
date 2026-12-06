using System.Text.RegularExpressions;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler.Utils;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Logging.Diagnostics;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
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
        var resetPath = ReadLink(receipt, "Enter the emailed code");
        resetPath.Should().Be(pathBase + Get.Page.User.ResetPassword);
        var code = WebUtility.HtmlDecode(await deliveredCode.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        var newPassword = CredentialsProvider.GenerateCredentials().Password;
        var fields = new Dictionary<string, string>
        {
            ["Input.Email"] = credentials.EmailAddress, ["Input.ResetCode"] = code,
            ["Input.NewPassword"] = newPassword, ["Input.ConfirmPassword"] = credentials.Password
        };
        using var mismatch = await SubmitRecoveryFormAsync(client, resetPath, fields);
        mismatch.StatusCode.Should().Be(HttpStatusCode.OK);
        var errorPage = WebUtility.HtmlDecode(await mismatch.Content.ReadAsStringAsync());
        errorPage.Should().Contain("The passwords do not match.");
        errorPage.Should().MatchRegex("""<input\b(?=[^>]*\bname="Input\.ConfirmPassword")(?=[^>]*\baria-invalid="true")[^>]*>""");
        errorPage.Should().NotMatchRegex("""<input\b(?=[^>]*\bname="Input\.(Email|ResetCode|NewPassword)")(?=[^>]*\baria-invalid="true")[^>]*>""");
        errorPage.Contains(code, StringComparison.Ordinal).Should().BeFalse();
        errorPage.Contains(newPassword, StringComparison.Ordinal).Should().BeFalse();
        errorPage.Contains(credentials.Password, StringComparison.Ordinal).Should().BeFalse();

        fields["Input.NewPassword"] = fields["Input.ConfirmPassword"] = "weak";
        using var weak = await SubmitRecoveryFormAsync(client, resetPath, fields);
        weak.StatusCode.Should().Be(HttpStatusCode.OK);
        var policyErrorPage = await weak.Content.ReadAsStringAsync();
        policyErrorPage.Should().MatchRegex("""<input\b(?=[^>]*\bname="Input\.NewPassword")(?=[^>]*\baria-invalid="true")[^>]*>""");
        policyErrorPage.Should().NotMatchRegex("""<input\b(?=[^>]*\bname="Input\.(Email|ResetCode|ConfirmPassword)")(?=[^>]*\baria-invalid="true")[^>]*>""");
        fields["Input.NewPassword"] = fields["Input.ConfirmPassword"] = newPassword;
        fields["Input.ResetCode"] = "invalid-code";
        using var invalid = await SubmitRecoveryFormAsync(client, resetPath, fields);
        invalid.StatusCode.Should().Be(HttpStatusCode.OK);
        var tokenErrorPage = await invalid.Content.ReadAsStringAsync();
        tokenErrorPage.Should().Contain(users.ErrorDescriber.InvalidToken().Description);
        tokenErrorPage.Should().MatchRegex("""<input\b(?=[^>]*\bname="Input\.ResetCode")(?=[^>]*\baria-invalid="true")[^>]*>""");
        fields["Input.ResetCode"] = code;
        using var reset = await SubmitRecoveryFormAsync(client, resetPath, fields);
        reset.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        reset.Headers.Location!.OriginalString.Should().Be(loginPath);
        using var replay = await SubmitRecoveryFormAsync(client, resetPath, fields);
        replay.StatusCode.Should().Be(HttpStatusCode.OK);
        (await replay.Content.ReadAsStringAsync()).Should().Contain(users.ErrorDescriber.InvalidToken().Description);

        var loginToken = await PageTestHelper.GetAntiforgeryTokenAsync(client, loginPath);
        using var oldLogin = await PostPasswordAsync(credentials.Password);
        oldLogin.StatusCode.Should().Be(HttpStatusCode.OK);
        (await oldLogin.Content.ReadAsStringAsync()).Should().Contain("Invalid login attempt.");
        using var newLogin = await PostPasswordAsync(newPassword);
        newLogin.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        var challenge = newLogin.Headers.Location!.OriginalString;
        challenge.Should().StartWith(pathBase + Get.Page.User.LoginWith2Fa);
        var challengeToken = await PageTestHelper.GetAntiforgeryTokenAsync(client, challenge);
        using var challengeForm = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Login2FaModel.TwoFactorCode"] = TotpUtils.GenerateTotpCode(authenticatorKey), ["__RequestVerificationToken"] = challengeToken
        });
        using var signedIn = await client.PostAsync(challenge, challengeForm);
        signedIn.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        signedIn.Headers.Location!.OriginalString.Should().Be(pathBase + Get.Page.Root.Home);
        using var profile = await client.GetAsync(pathBase + Get.Page.User.Profile.Details);
        profile.StatusCode.Should().Be(HttpStatusCode.OK);

        async Task<HttpResponseMessage> PostPasswordAsync(string password)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Input.Email"] = credentials.EmailAddress, ["Input.Password"] = password, ["__RequestVerificationToken"] = loginToken
            });
            return await client.PostAsync(loginPath, form);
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
        }
        foreach (var address in new[] { pending, unknown, confirmed.ToUpperInvariant() })
        {
            using var forgot = await SubmitRecoveryFormAsync(client, Get.Page.User.ForgotPassword, new() { ["Email"] = address });
            forgot.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            forgot.Headers.Location!.OriginalString.Should().Be(Get.Page.User.ForgotPassword);
            var receipt = await client.GetStringAsync(forgot.Headers.Location);
            receipt.Should().Contain("If your account has a confirmed email address, check your inbox for a password reset code.")
                .And.NotContain(address);
            ReadLink(receipt, "Enter the emailed code").Should().Be(Get.Page.User.ResetPassword);
        }
        application.Services.GetRequiredService<RegistrationEmailQueue>().Requests.Complete();
        var worker = application.Services.GetServices<IHostedService>().OfType<RegistrationEmailWorker>().Single();
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await sender.Received(1).SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), confirmed, Arg.Any<string>());
        await sender.DidNotReceive().SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), Arg.Is<string>(address => address != confirmed), Arg.Any<string>());
    }

    private static async Task<HttpResponseMessage> SubmitRecoveryFormAsync(HttpClient client, string path, Dictionary<string, string> fields)
    {
        var html = await client.GetStringAsync(path);
        html.Should().Contain($"action=\"{path}\"");
        foreach (var name in fields.Keys)
            html.Should().Contain($"name=\"{name}\"");
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>(fields)
        {
            ["__RequestVerificationToken"] = PageTestHelper.ReadAntiforgeryToken(html)
        });
        return await client.PostAsync(path, form);
    }

    [Theory]
    [DataInline("/User/ResetPassword")]
    [DataInline("/User/ForgotPassword")]
    [DataInline("/User/Register")]
    [DataInline("/System/Setup")]
    [DataInline("/ResendConfirmationEmail")]
    public async Task Identity_Page_Exception_Models_Should_Include_The_Buffered_Form(DrnTestContext context, string viewPath)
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
        RequestBufferingState.TryEnableBuffering(http, settings.Features).IsBuffered.Should().BeTrue();
        http.SetEndpoint(route);

        var diagnosticUrl = HttpScopeMiddleware.GetDiagnosticUrl(http.Request, DiagnosticSanitizer.FromSettings(settings));
        diagnosticUrl.Should().Be(http.Request.Path.Value + "?page=1");
        var model = await scope.ServiceProvider.GetRequiredService<IExceptionUtils>().CreateErrorPageModelAsync(http, new InvalidOperationException("failure"));
        model.RequestBody.Should().Be("field=fixture");
    }

    private static string ReadLink(string html, string label) => WebUtility.HtmlDecode(
        PageLink().Matches(html).Single(match => match.Groups["label"].Value == label).Groups["href"].Value);

    [GeneratedRegex("""<a\b[^>]*\bhref="(?<href>[^"]+)"[^>]*>(?<label>[^<]+)</a>""", RegexOptions.None, 1000)]
    private static partial Regex PageLink();
}
