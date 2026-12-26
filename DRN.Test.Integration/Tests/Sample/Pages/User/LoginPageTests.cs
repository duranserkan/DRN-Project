using System.Net.Http.Json;
using System.Text.RegularExpressions;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Integration.Helpers;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Sample.Domain.SampleIdentity.Users;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;

namespace DRN.Test.Integration.Tests.Sample.Pages.User;

public partial class LoginPageTests
{
    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Registration_Should_Allow_Password_Setup_Even_After_A_Failed_Delivery_And_Restart(DrnTestContext context, bool failFirstDelivery)
    {
        context.AddToConfiguration("Identity:RequireConfirmedAccount", "false");
        context.AddToConfiguration("Identity:RequireConfirmedPhoneNumber", "false");
        var cancellationToken = TestContext.Current.CancellationToken;
        var credentials = CredentialsProvider.GenerateCredentials();
        var email = credentials.EmailAddress;
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var confirmation = PageTestHelper.CaptureConfirmationLink(sender, email);
        var setup = PageTestHelper.CaptureResetCode(sender, email);
        if (failFirstDelivery)
        {
            var unavailable = Substitute.For<IEmailSender<SampleUser>>();
            unavailable.SendConfirmationLinkAsync(Arg.Any<SampleUser>(), email, Arg.Any<string>())
                .Returns(Task.FromException(new IOException("Delivery unavailable")));
            await using (var first = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
                             builder.ConfigureServices(services => PageTestHelper.AddStubEmailSender(services, unavailable))))
            {
                await context.ContainerContext.BindExternalDependenciesAsync();
                using var browser = first.CreateClient(new() { AllowAutoRedirect = false });
                await RegisterAsync(browser);
            }
            await unavailable.Received(1).SendConfirmationLinkAsync(Arg.Any<SampleUser>(), email, Arg.Any<string>());
        }

        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services => PageTestHelper.AddStubEmailSender(services, sender)));
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        var identity = Get.Endpoint.User.Identity;
        if (failFirstDelivery)
        {
            using var retry = await client.PostAsJsonAsync(identity.RegisterController.ResendConfirmationEmail.RoutePattern,
                new ResendConfirmationEmailRequest { Email = email }, cancellationToken);
            retry.StatusCode.Should().Be(HttpStatusCode.OK);
        }
        else await RegisterAsync(client);
        var deliveredLink = await confirmation.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        var link = new Uri(WebUtility.HtmlDecode(deliveredLink));
        setup.IsCompleted.Should().BeFalse();
        using var confirmed = await PageTestHelper.ConfirmEmailAsync(client, link.PathAndQuery);
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        confirmed.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        (await confirmed.Content.ReadAsStringAsync(cancellationToken)).Should().Contain("Email confirmed")
            .And.Contain($"href=\"{Get.Page.User.ForgotPassword}\"");
        var resetCode = await setup.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        await sender.Received(1).SendConfirmationLinkAsync(Arg.Any<SampleUser>(), email, Arg.Any<string>());
        using var reset = await client.PostAsJsonAsync(identity.PasswordController.Reset.RoutePattern,
            new ResetPasswordRequest { Email = email, NewPassword = credentials.Password, ResetCode = resetCode }, cancellationToken);
        reset.StatusCode.Should().Be(HttpStatusCode.OK);
        using var afterConfirmation = await PageTestHelper.PostFormAsync(client, Get.Page.User.Login, new()
        {
            ["Input.Email"] = credentials.EmailAddress,
            ["Input.Password"] = credentials.Password
        });
        afterConfirmation.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        afterConfirmation.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Management.EnableAuthenticator);

        async Task RegisterAsync(HttpClient browser)
        {
            using var registered = await PageTestHelper.PostFormAsync(browser, Get.Page.User.Register, new() { ["Input.Email"] = email });
            registered.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            registered.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Login);
            var receipt = await browser.GetStringAsync(registered.Headers.Location, cancellationToken);
            receipt.Should().Contain("If you still need a confirmation link, you can request another.").And.NotContain(email);
        }
    }

    [Theory]
    [DataInline]
    public async Task Lockout_Page_Should_Render_The_Configured_Duration(DrnTestContext context)
    {
        var app = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
            services.PostConfigure<IdentityOptions>(options => options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(7))));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = app.CreateClient();
        using var response = await client.GetAsync(Get.Page.User.Lockout, TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain("7 minutes");
    }

    [Theory]
    [DataInline]
    public async Task Recovery_Page_Should_Display_Codes_Only_After_Valid_Proof(DrnTestContext context)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var application = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<SampleProgram>();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = await PageTestHelper.CreateMfaUserAsync(users);
        var recoveryCode = await PageTestHelper.SignInWithRecoveryCodeAsync(client, users, account);
        var enrollment = Get.Page.User.Management.EnableAuthenticator;
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, enrollment);
        var verify = enrollment + "?handler=Verify";
        using var denied = await PageTestHelper.PostFormAsync(client, verify, new() { ["QrCodeVerify.Code"] = recoveryCode }, token);
        denied.StatusCode.Should().Be(HttpStatusCode.OK);
        var rejectedHtml = await denied.Content.ReadAsStringAsync(cancellationToken);
        rejectedHtml.Contains("Save these recovery codes", StringComparison.Ordinal).Should().BeFalse();
        RecoveryCodeEntry().IsMatch(rejectedHtml).Should().BeFalse();
        rejectedHtml.Contains(recoveryCode, StringComparison.Ordinal).Should().BeFalse();
        using var replacement = await PageTestHelper.PostFormAsync(client, verify, new()
        {
            ["QrCodeVerify.Code"] = TotpUtils.GenerateTotpCode(account.AuthenticatorKey)
        }, token);
        replacement.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await replacement.Content.ReadAsStringAsync(cancellationToken);
        html.Contains("Save these recovery codes", StringComparison.Ordinal).Should().BeTrue();
        var entries = RecoveryCodeEntry().Matches(html);
        entries.Count.Should().BePositive();
        using var verifyScope = application.Services.CreateScope();
        var persisted = verifyScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var stored = await persisted.FindByIdAsync(account.User.Id);
        Assert.NotNull(stored);
        entries.Count.Should().Be(await persisted.CountRecoveryCodesAsync(stored));
        entries.Select(entry => entry.Groups["code"].Value).Distinct().Count().Should().Be(entries.Count);
    }

    [GeneratedRegex("""<li>\s*<code\b[^>]*>(?<code>[^<\s]+)</code>\s*</li>""", RegexOptions.None, 1000)]
    private static partial Regex RecoveryCodeEntry();

    [Theory]
    [DataInline(true)]
    [DataInline(false)]
    public async Task Login_Page_Should_Issue_First_Admin_Ticket_After_Formatted_2Fa_For_Renamed_User(
        DrnTestContext context, bool mandatory)
    {
        var credentials = CredentialsProvider.GenerateCredentials();
        context.AddToConfiguration("Identity:InitialSystemAdminEmail", credentials.EmailAddress);
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            if (!mandatory)
                services.PostConfigure<AuthorizationOptions>(options =>
                {
                    options.DefaultPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
                    options.FallbackPolicy = options.DefaultPolicy;
                });
        }));
        await InitialSetupDatabase.PrepareAsync(context, application, grantsAdmin: true);
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, _, authenticatorKey) = await PageTestHelper.CreateMfaUserAsync(manager, credentials);
        (await manager.SetUserNameAsync(user, $"renamed-{Guid.NewGuid():N}")).Succeeded.Should().BeTrue();
        if (mandatory) await PageTestHelper.AddRememberedClientCookieAsync(client, scope.ServiceProvider, user);

        using var loginResponse = await PageTestHelper.PostFormAsync(client, Get.Page.User.Login, new()
        {
            ["Input.Email"] = credentials.EmailAddress,
            ["Input.Password"] = credentials.Password,
            ["Input.ReturnUrl"] = Get.Page.User.Profile.Details
        });
        loginResponse.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        var challengePath = loginResponse.Headers.Location!.OriginalString;
        challengePath.Should().StartWith(Get.Page.User.LoginWith2Fa + "?");
        (await manager.IsInRoleAsync(user, UserRoles.SystemAdmin)).Should().BeFalse();

        // Incomplete MFA principal must render Login without bouncing to Home in a redirect loop.
        using var loginDuringMfa = await client.GetAsync(Get.Page.User.Login);
        loginDuringMfa.StatusCode.Should().Be(HttpStatusCode.OK);
        (await loginDuringMfa.Content.ReadAsStringAsync()).Should()
            .Contain($"href=\"{Get.Page.User.Logout}\"")
            .And.NotContain($"href=\"{Get.Page.Root.Home}\"");
        var info = Get.Endpoint.User.Identity.ManagementController.GetInfo.RoutePattern!;
        using var partial = await client.GetAsync(info);
        partial.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, challengePath);
        using var rejected = await PageTestHelper.PostFormAsync(client, challengePath, new()
        {
            ["Login2FaModel.TwoFactorCode"] = "abcdef"
        }, token);
        rejected.StatusCode.Should().Be(HttpStatusCode.OK);
        (await rejected.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .Should().Contain("Invalid authenticator code.").And.NotContain("value=\"abcdef\"");
        (await manager.IsInRoleAsync(user, UserRoles.SystemAdmin)).Should().BeFalse();

        var totp = TotpUtils.GenerateTotpCode(authenticatorKey);
        var spacedTotp = $"{totp[..3]} {totp[3..]}";
        using var challengeResponse = await PageTestHelper.PostFormAsync(client, Get.Page.User.LoginWith2Fa, new()
        {
            ["Login2FaModel.TwoFactorCode"] = spacedTotp,
            ["Login2FaModel.ReturnUrl"] = Get.Page.User.Profile.Details
        }, token);
        challengeResponse.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        challengeResponse.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Profile.Details);

        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var cookies = SetCookieHeaderValue.ParseList(challengeResponse.Headers.GetValues(HeaderNames.SetCookie).ToArray());
        var issuedCookie = cookies.Single(cookie => cookie.Name.Value == options.Cookie.Name);
        var ticket = options.TicketDataFormat.Unprotect(issuedCookie.Value.Value!);
        ticket!.Principal.IsInRole(UserRoles.SystemAdmin).Should().BeTrue();
        using var completed = await client.GetAsync(info);
        completed.StatusCode.Should().Be(HttpStatusCode.OK);

        using var loginAfterMfa = await client.GetAsync(Get.Page.User.Login);
        loginAfterMfa.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        loginAfterMfa.Headers.Location!.OriginalString.Should().Be(Get.Page.Root.Home);
    }

    [Theory]
    [DataInline("login")]
    [DataInline("2fa")]
    [DataInline("authenticator")]
    public async Task Throttled_Identity_Forms_Should_Render_Html_429_With_Return_Links(DrnTestContext context, string scenario)
    {
        const string pathBase = "/gateway";
        context.AddToConfiguration("DrnAppFeatures:DrnRateLimit:Disabled", "false");
        context.AddToConfiguration("DrnAppFeatures:DrnRateLimit:IdentityPermitLimit", scenario == "login" ? "1" : "2");
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(new PathBaseStartupFilter(pathBase))));
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");

        string postPath;
        string expectedReturnPath;
        string expectedLabel;
        string token;
        Dictionary<string, string> firstFields;
        Dictionary<string, string> throttledFields;
        const string secretProbe = "secret-throttled-probe";

        if (scenario == "login")
        {
            expectedReturnPath = pathBase + Get.Page.User.Login;
            postPath = expectedReturnPath;
            expectedLabel = "Return to sign in";
            token = await PageTestHelper.GetAntiforgeryTokenAsync(client, expectedReturnPath);
            firstFields = new() { ["Input.Email"] = "first@example.test", ["Input.Password"] = "wrong-password-1" };
            throttledFields = new() { ["Input.Email"] = "probe@example.test", ["Input.Password"] = secretProbe };
        }
        else if (scenario == "2fa")
        {
            using var scope = application.Services.CreateScope();
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var (_, credentials, _) = await PageTestHelper.CreateMfaUserAsync(manager);
            using var login = await PageTestHelper.PostFormAsync(client, pathBase + Get.Page.User.Login, new()
            {
                ["Input.Email"] = credentials.EmailAddress, ["Input.Password"] = credentials.Password
            });
            login.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            postPath = login.Headers.Location!.OriginalString;
            expectedReturnPath = pathBase + Get.Page.User.LoginWith2Fa;
            postPath.Should().StartWith(expectedReturnPath);
            expectedLabel = "Return to two-factor verification";
            token = await PageTestHelper.GetAntiforgeryTokenAsync(client, postPath);
            firstFields = new() { ["Login2FaModel.TwoFactorCode"] = "abcdef" };
            throttledFields = new() { ["Login2FaModel.TwoFactorCode"] = secretProbe };
        }
        else
        {
            using var scope = application.Services.CreateScope();
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var credentials = CredentialsProvider.GenerateCredentials();
            await PageTestHelper.CreateConfirmedUserAsync(manager, credentials.EmailAddress, credentials.Password);
            using var login = await PageTestHelper.PostFormAsync(client, pathBase + Get.Page.User.Login, new()
            {
                ["Input.Email"] = credentials.EmailAddress, ["Input.Password"] = credentials.Password
            });
            login.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            expectedReturnPath = pathBase + Get.Page.User.Management.EnableAuthenticator;
            login.Headers.Location!.OriginalString.Should().Be(expectedReturnPath);
            postPath = expectedReturnPath + "?handler=Verify";
            expectedLabel = "Return to authenticator setup";
            token = await PageTestHelper.GetAntiforgeryTokenAsync(client, expectedReturnPath);
            firstFields = new() { ["QrCodeVerify.Code"] = "abcdef" };
            throttledFields = new() { ["QrCodeVerify.Code"] = secretProbe };
        }

        using var allowed = await PageTestHelper.PostFormAsync(client, postPath, firstFields, token);
        allowed.StatusCode.Should().Be(HttpStatusCode.OK);

        using var rejected = await PageTestHelper.PostFormAsync(client, postPath, throttledFields, token);
        rejected.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        rejected.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        rejected.Headers.CacheControl!.NoStore.Should().BeTrue();
        rejected.Headers.GetValues("Content-Security-Policy").Should().ContainSingle();
        var retrySeconds = (int?)rejected.Headers.RetryAfter?.Delta?.TotalSeconds;
        var expectedWait = retrySeconds is > 0
            ? retrySeconds == 1 ? "Wait 1 second" : $"Wait {retrySeconds} seconds"
            : "Wait one minute";
        var html = await rejected.Content.ReadAsStringAsync();
        html.Should().Contain(">Too many attempts</h1>")
            .And.Contain(expectedWait)
            .And.Contain("aria-label=\"Request reference\"")
            .And.Contain($"href=\"{expectedReturnPath}\"")
            .And.Contain($">{expectedLabel}</a>")
            .And.NotContain(secretProbe);

        using var retryForm = await client.GetAsync(expectedReturnPath);
        retryForm.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
