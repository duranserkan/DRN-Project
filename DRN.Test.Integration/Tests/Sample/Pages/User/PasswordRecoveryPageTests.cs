using System.Net.Http.Json;
using System.Text;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Sample.Pages.User;

public class PasswordRecoveryPageTests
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
        var continuation = PageTestHelper.ReadLink(await client.GetStringAsync(loginPath), "Continue");
        var forgotPath = PageTestHelper.ReadLink(await client.GetStringAsync(continuation), "Forgot password?");
        forgotPath.Should().Be(pathBase + Get.Page.User.ForgotPassword);
        string receipt;
        try
        {
            using var forgot = await SubmitRecoveryFormAsync(client, forgotPath, credentials.EmailAddress)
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
        html.Contains("name=\"referrer\" content=\"no-referrer\"", StringComparison.Ordinal).Should().BeTrue();
        var token = RazorPageForm.ReadAntiforgeryToken(html);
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
        foreach (var link in new[] { resetLink, resetPath + "?ticket=invalid" })
        {
            using var rejected = await client.GetAsync(link, TestContext.Current.CancellationToken);
            rejected.StatusCode.Should().Be(HttpStatusCode.OK);
            var page = await rejected.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            PageTestHelper.AssertPageHeading(page, "Request a new link");
            page.Contains("<form", StringComparison.OrdinalIgnoreCase).Should().BeFalse();
            page.Contains("<input", StringComparison.OrdinalIgnoreCase).Should().BeFalse();
            page.Contains("<script", StringComparison.OrdinalIgnoreCase).Should().BeFalse();
            page.Contains("name=\"referrer\" content=\"no-referrer\"", StringComparison.Ordinal).Should().BeTrue();
            PageTestHelper.ReadLink(page, "Request a new password link").Should().Be(forgotPath);
        }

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
        }, RazorPageForm.ReadAntiforgeryToken(challengePage));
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
        var confirmed = CredentialsProvider.GenerateCredentials().EmailAddress;
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
            PageTestHelper.AddStubEmailSender(services, sender)));
        await using (application)
        {
            await context.ContainerContext.BindExternalDependenciesAsync();
            using var client = application.CreateClient(new() { AllowAutoRedirect = false });
            using var scope = application.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var pending = CredentialsProvider.GenerateCredentials().EmailAddress;
            var unknown = CredentialsProvider.GenerateCredentials().EmailAddress;
            (await users.CreateAsync(new SampleUser { Email = confirmed, UserName = confirmed, EmailConfirmed = true })).Succeeded.Should().BeTrue();
            (await users.CreateAsync(new SampleUser { Email = pending, UserName = pending })).Succeeded.Should().BeTrue();

            var cancellationToken = TestContext.Current.CancellationToken;
            foreach (var path in new[] { Get.Page.User.ForgotPassword, Get.Page.User.ResetPassword })
            {
                using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["Email"] = confirmed });
                using var missingToken = await client.PostAsync(path, form, cancellationToken);
                missingToken.StatusCode.Should().Be(HttpStatusCode.BadRequest);
                using var missingBoundary = new StringContent("malformed", Encoding.UTF8, "multipart/form-data");
                using var malformed = await client.PostAsync(path, missingBoundary, cancellationToken);
                malformed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            }
            string? message = null;
            foreach (var address in new[] { pending, unknown, confirmed.ToUpperInvariant() })
            {
                using var forgot = await SubmitRecoveryFormAsync(client, Get.Page.User.ForgotPassword, address);
                forgot.StatusCode.Should().Be(HttpStatusCode.SeeOther);
                forgot.Headers.Location!.OriginalString.Should().Be(Get.Page.User.ForgotPassword);
                var receipt = await client.GetStringAsync(forgot.Headers.Location, cancellationToken);
                var output = PageTestHelper.ReadReceipt(receipt);
                message ??= output;
                (message == output).Should().BeTrue();
                const string expected = "If your account has a confirmed email address, check your inbox for a password reset link.";
                output.StartsWith(expected, StringComparison.Ordinal).Should().BeTrue();
                receipt.Contains(address, StringComparison.OrdinalIgnoreCase).Should().BeFalse();
                PageTestHelper.ReadLink(receipt, "Resend confirmation email").Should().Be(Get.Page.User.ResendConfirmationEmail);
            }
        }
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

    private static async Task<HttpResponseMessage> SubmitRecoveryFormAsync(HttpClient client, string path, string email)
    {
        var html = await client.GetStringAsync(path, TestContext.Current.CancellationToken);
        var form = PageTestHelper.ReadEmailForm(html, "Email");
        form.Attributes.Contains($"action=\"{path}\"", StringComparison.Ordinal).Should().BeTrue();
        return await PageTestHelper.PostFormAsync(client, path, new() { ["Email"] = email }, RazorPageForm.ReadAntiforgeryToken(form.Body));
    }

    [Theory]
    [DataInline]
    public async Task Credential_Pages_Should_Mark_The_Routed_Endpoint_As_An_Identity_Request(DrnTestContext context)
    {
        var application = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<SampleProgram>();
        var accessor = application.Services.GetRequiredService<IEndpointAccessor>();
        string[] paths =
        [
            "/User/ResetPassword", "/User/Login", "/User/Register", "/User/ConfirmEmail",
            "/User/ForgotPassword", "/System/Setup", "/User/ResendConfirmationEmail"
        ];
        foreach (var path in paths)
        {
            var route = accessor.Endpoints.OfType<RouteEndpoint>().FirstOrDefault(endpoint =>
                endpoint.Metadata.GetMetadata<PageActionDescriptor>()?.ViewEnginePath == path);
            route.Should().NotBeNull("the credential page {0} must be routed", path);
            route!.Metadata.GetMetadata<IdentityRequestAttribute>().Should().NotBeNull("{0} handles credentials", path);
        }
    }
}
