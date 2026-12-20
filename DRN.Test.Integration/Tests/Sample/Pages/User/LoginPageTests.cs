using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Integration.Helpers;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Sample.Domain.SampleIdentity.Users;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;

namespace DRN.Test.Integration.Tests.Sample.Pages.User;

public class LoginPageTests
{
    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Email_Confirmation_Should_Allow_Delivery_Retry_After_Registration(DrnTestContext context, bool failFirstDelivery)
    {
        context.AddToConfiguration("Identity:RequireConfirmedAccount", "false");
        context.AddToConfiguration("Identity:RequireConfirmedPhoneNumber", "false");
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var firstAttempt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retryLink = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? resetCode = null;
        sender.SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), Arg.Any<string>(), Arg.Do<string>(code => resetCode = code))
            .Returns(Task.CompletedTask);
        sender.SendConfirmationLinkAsync(Arg.Any<SampleUser>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(call =>
            {
                if (firstAttempt.TrySetResult() && failFirstDelivery) return Task.FromException(new IOException("Delivery unavailable"));
                retryLink.TrySetResult(call.ArgAt<string>(2));
                return Task.CompletedTask;
            });
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services => PageTestHelper.AddStubEmailSender(services, sender)));
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        var credentials = CredentialsProvider.GenerateCredentials();
        var queue = application.Services.GetRequiredService<RegistrationEmailQueue>();
        var initialSlots = queue.Requests.AvailableSlots;
        using var registered = await PageTestHelper.PostFormAsync(client, Get.Page.User.Register, new() { ["Input.Email"] = credentials.EmailAddress });
        registered.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        registered.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Login);
        await firstAttempt.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await PageTestHelper.WaitForRegistrationEmailSlotsAsync(queue, initialSlots);
        await sender.Received(1).SendConfirmationLinkAsync(Arg.Any<SampleUser>(), credentials.EmailAddress, Arg.Any<string>());

        if (failFirstDelivery)
        {
            using var retryPage = await client.GetAsync(Get.Page.User.Login);
            (await retryPage.Content.ReadAsStringAsync()).Should().Contain("If you still need a confirmation link, you can request another.");
        }
        var identity = Get.Endpoint.User.Identity;
        using var retry = await client.PostAsJsonAsync(identity.RegisterController.ResendConfirmationEmail.RoutePattern,
            new ResendConfirmationEmailRequest { Email = credentials.EmailAddress });
        retry.StatusCode.Should().Be(HttpStatusCode.OK);
        var deliveredLink = await retryLink.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var link = new Uri(WebUtility.HtmlDecode(deliveredLink));
        using var confirmed = await PageTestHelper.ConfirmEmailAsync(client, link.PathAndQuery);
        await PageTestHelper.DrainRegistrationEmailWorkerAsync(application.Services);
        await sender.Received(failFirstDelivery ? 2 : 1).SendConfirmationLinkAsync(Arg.Any<SampleUser>(), credentials.EmailAddress, Arg.Any<string>());
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        confirmed.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        (await confirmed.Content.ReadAsStringAsync()).Should().Contain("Email confirmed")
            .And.Contain($"href=\"{Get.Page.User.ForgotPassword}\"");
        using var reset = await client.PostAsJsonAsync(identity.PasswordController.Reset.RoutePattern,
            new ResetPasswordRequest { Email = credentials.EmailAddress, NewPassword = credentials.Password, ResetCode = resetCode! });
        reset.StatusCode.Should().Be(HttpStatusCode.OK);
        using var afterConfirmation = await PageTestHelper.PostFormAsync(client, Get.Page.User.Login, new()
        {
            ["Input.Email"] = credentials.EmailAddress,
            ["Input.Password"] = credentials.Password
        });
        afterConfirmation.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        afterConfirmation.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Management.EnableAuthenticator);
    }

    [Theory]
    [DataInline]
    public async Task Recovery_Code_Replacement_Should_End_The_Local_Session_When_SignOut_Is_Forwarded(DrnTestContext context)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services => services.ConfigureApplicationCookie(cookie =>
                cookie.ForwardSignOut = IdentityConstants.ExternalScheme)));
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, credentials, key) = await PageTestHelper.CreateMfaUserAsync(users);
        var recoveryCode = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        using var login = await PageTestHelper.PostFormAsync(client, Get.Page.User.Login, new()
        {
            ["Input.Email"] = credentials.EmailAddress,
            ["Input.Password"] = credentials.Password
        });
        login.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        using var challenge = await PageTestHelper.PostFormAsync(client, login.Headers.Location!.OriginalString, new()
        {
            ["Login2FaModel.UseRecoveryCode"] = "true",
            ["Login2FaModel.TwoFactorCode"] = recoveryCode
        });
        challenge.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        var info = Get.Endpoint.User.Identity.ManagementController.GetInfo.RoutePattern!;
        using var before = await client.GetAsync(info);
        before.StatusCode.Should().Be(HttpStatusCode.OK);
        var enrollment = Get.Page.User.Management.EnableAuthenticator;
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, enrollment);
        var verify = enrollment + "?handler=Verify";
        using var denied = await PageTestHelper.PostFormAsync(client, verify, new() { ["QrCodeVerify.Code"] = recoveryCode }, token);
        denied.StatusCode.Should().Be(HttpStatusCode.OK);
        (await denied.Content.ReadAsStringAsync()).Should().NotContain("Save these recovery codes");
        (await ReadFailureCountAsync(application.Services, credentials.EmailAddress)).Should().Be(1);
        using var replacement = await PageTestHelper.PostFormAsync(client, verify, new()
        {
            ["QrCodeVerify.Code"] = TotpUtils.GenerateTotpCode(key)
        }, token);
        replacement.StatusCode.Should().Be(HttpStatusCode.OK);
        replacement.Headers.CacheControl!.NoStore.Should().BeTrue();
        (await replacement.Content.ReadAsStringAsync()).Should().Contain("Save these recovery codes");
        (await ReadFailureCountAsync(application.Services, credentials.EmailAddress)).Should().Be(0);
        using var after = await client.GetAsync(info);
        after.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        after.Headers.Location.Should().BeNull();
    }

    [Theory]
    [DataInline]
    public async Task Login_Page_Should_Record_Failed_Password_Attempts_For_Lockout(DrnTestContext context)
    {
        using var client = await context.ApplicationContext.CreateClientAsync<SampleProgram>();
        var credentials = CredentialsProvider.GenerateCredentials();
        int failureLimit;
        using (var seed = context.ApplicationContext.GetCreatedApplication<SampleProgram>()!.Services.CreateScope())
        {
            var seedUsers = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            failureLimit = seedUsers.Options.Lockout.MaxFailedAccessAttempts;
            await PageTestHelper.CreateConfirmedUserAsync(seedUsers, credentials.EmailAddress, credentials.Password);
        }

        var antiforgeryToken = await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Login);
        for (var i = 0; i < failureLimit; i++)
        {
            using var response = await PageTestHelper.PostFormAsync(client, Get.Page.User.Login, new()
            {
                ["Input.Email"] = credentials.EmailAddress,
                ["Input.Password"] = $"{credentials.Password}-wrong"
            }, antiforgeryToken);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var scope = context.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var user = await userManager.FindByEmailAsync(credentials.EmailAddress);

        user.Should().NotBeNull();
        (await userManager.IsLockedOutAsync(user)).Should().BeTrue();
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Password_Login_Should_Preserve_Mfa_Failures_Until_Lockout_Or_Success(
        DrnTestContext context, bool completeMfa)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>();
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, credentials, authenticatorKey) = await PageTestHelper.CreateMfaUserAsync(manager);
        var email = credentials.EmailAddress;
        (await manager.GetLockoutEnabledAsync(user)).Should().BeTrue();
        var failureLimit = manager.Options.Lockout.MaxFailedAccessAttempts;
        failureLimit.Should().BeGreaterThan(1);
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Login);
        var challengePath = Get.Page.User.LoginWith2Fa;
        var invalidAttempts = completeMfa ? failureLimit - 1 : failureLimit;
        var passwordFields = new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = credentials.Password };

        for (var attempt = 1; attempt <= invalidAttempts; attempt++)
        {
            using var loginResponse = await PageTestHelper.PostFormAsync(client, Get.Page.User.Login, passwordFields, token);
            loginResponse.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            challengePath = loginResponse.Headers.Location!.OriginalString;
            challengePath.Should().StartWith(Get.Page.User.LoginWith2Fa);
            (await ReadFailureCountAsync(application.Services, email)).Should().Be(attempt - 1);

            token = await PageTestHelper.GetAntiforgeryTokenAsync(client, challengePath);
            if (attempt == 1)
            {
                var queryOnly = QueryHelpers.AddQueryString(challengePath, "Login2FaModel.TwoFactorCode", "abcdef");
                using var queryResponse = await PageTestHelper.PostFormAsync(client, queryOnly, [], token);
                queryResponse.StatusCode.Should().Be(HttpStatusCode.OK);
                (await ReadFailureCountAsync(application.Services, email)).Should().Be(0);
            }
            using var challengeResponse = await PageTestHelper.PostFormAsync(client, challengePath, new()
            {
                // Pass the page's length validation without risking a valid TOTP collision.
                ["Login2FaModel.TwoFactorCode"] = "abcdef"
            }, token);
            if (attempt < failureLimit)
            {
                challengeResponse.StatusCode.Should().Be(HttpStatusCode.OK);
                challengeResponse.Headers.CacheControl!.NoStore.Should().BeTrue();
                (await challengeResponse.Content.ReadAsStringAsync()).Should().Contain("Invalid authenticator code.")
                    .And.NotContain("value=\"abcdef\"");
                (await ReadFailureCountAsync(application.Services, email)).Should().Be(attempt);
            }
            else
            {
                challengeResponse.StatusCode.Should().Be(HttpStatusCode.SeeOther);
                challengeResponse.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Lockout);
            }
        }

        if (completeMfa)
        {
            using var successResponse = await PageTestHelper.PostFormAsync(client, challengePath, new()
            {
                ["Login2FaModel.TwoFactorCode"] = TotpUtils.GenerateTotpCode(authenticatorKey)
            }, token);
            successResponse.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            successResponse.Headers.Location!.OriginalString.Should().Be(Get.Page.Root.Home);
            (await ReadFailureCountAsync(application.Services, email)).Should().Be(0);
            return;
        }

        using var lockoutPage = await client.GetAsync(Get.Page.User.Lockout);
        lockoutPage.StatusCode.Should().Be(HttpStatusCode.OK);
        var lockoutHtml = await lockoutPage.Content.ReadAsStringAsync();
        lockoutHtml.Should().Contain("5 minutes");

        // Lockout signed out the partial MFA principal, so acquire a fresh anonymous antiforgery token.
        using var lockedOutResponse = await PageTestHelper.PostFormAsync(client, Get.Page.User.Login, passwordFields);
        lockedOutResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await lockedOutResponse.Content.ReadAsStringAsync()).Should().Contain("Invalid login attempt.");
    }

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

    private static async Task<int> ReadFailureCountAsync(IServiceProvider services, string email)
    {
        // A fresh scope reads persisted state instead of the setup context's tracked user.
        using var scope = services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var user = await manager.FindByEmailAsync(email);
        user.Should().NotBeNull();
        return await manager.GetAccessFailedCountAsync(user);
    }
}
