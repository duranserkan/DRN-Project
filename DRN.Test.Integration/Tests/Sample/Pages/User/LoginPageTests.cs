using System.Diagnostics;
using System.Net.Http.Json;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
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
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Register);
        var queue = application.Services.GetRequiredService<RegistrationEmailQueue>().Requests;
        var initialSlots = queue.AvailableSlots;
        using var registration = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Email"] = credentials.EmailAddress,
            ["__RequestVerificationToken"] = token
        });
        using var registered = await client.PostAsync(Get.Page.User.Register, registration);
        registered.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        registered.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Login);
        await firstAttempt.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var slotWait = Stopwatch.StartNew();
        while (queue.AvailableSlots != initialSlots && slotWait.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(25, TestContext.Current.CancellationToken);
        queue.AvailableSlots.Should().Be(initialSlots, "confirmation requests coalesce until the registration send releases its slot");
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
        confirmed.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        (await confirmed.Content.ReadAsStringAsync()).Should().Be("Thank you for confirming your email.");
        using var reset = await client.PostAsJsonAsync(identity.PasswordController.Reset.RoutePattern,
            new ResetPasswordRequest { Email = credentials.EmailAddress, NewPassword = credentials.Password, ResetCode = resetCode! });
        reset.StatusCode.Should().Be(HttpStatusCode.OK);
        token = await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Login);
        using var login = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Email"] = credentials.EmailAddress,
            ["Input.Password"] = credentials.Password,
            ["__RequestVerificationToken"] = token
        });
        using var afterConfirmation = await client.PostAsync(Get.Page.User.Login, login);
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
        using var reused = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["QrCodeVerify.Code"] = recoveryCode, ["__RequestVerificationToken"] = token
        });
        using var denied = await client.PostAsync(enrollment + "?handler=Verify", reused);
        denied.StatusCode.Should().Be(HttpStatusCode.OK);
        (await denied.Content.ReadAsStringAsync()).Should().NotContain("Save these recovery codes");
        (await ReadFailureCountAsync(application.Services, credentials.EmailAddress)).Should().Be(1);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["QrCodeVerify.Code"] = TotpUtils.GenerateTotpCode(key),
            ["__RequestVerificationToken"] = token
        });
        using var replacement = await client.PostAsync(enrollment + "?handler=Verify", form);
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
        var registerRequest = new RegisterRequest
        {
            Email = $"lockout-{Guid.NewGuid():N}@example.com",
            Password = CredentialsProvider.Credentials.Password
        };
        int failureLimit;
        using (var seed = context.ApplicationContext.GetCreatedApplication<SampleProgram>()!.Services.CreateScope())
        {
            var seedUsers = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            failureLimit = seedUsers.Options.Lockout.MaxFailedAccessAttempts;
            await PageTestHelper.CreateConfirmedUserAsync(seedUsers, registerRequest.Email, registerRequest.Password);
        }

        var antiforgeryToken = await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Login);
        for (var i = 0; i < failureLimit; i++)
        {
            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Input.Email"] = registerRequest.Email,
                ["Input.Password"] = $"{registerRequest.Password}-wrong",
                ["__RequestVerificationToken"] = antiforgeryToken
            });
            using var response = await client.PostAsync(Get.Page.User.Login, form);
        }

        using var scope = context.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var user = await userManager.FindByEmailAsync(registerRequest.Email);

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

        for (var attempt = 1; attempt <= invalidAttempts; attempt++)
        {
            using var loginForm = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Input.Email"] = email,
                ["Input.Password"] = credentials.Password,
                ["__RequestVerificationToken"] = token
            });
            using var loginResponse = await client.PostAsync(Get.Page.User.Login, loginForm);
            loginResponse.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            challengePath = loginResponse.Headers.Location!.OriginalString;
            challengePath.Should().StartWith(Get.Page.User.LoginWith2Fa);
            (await ReadFailureCountAsync(application.Services, email)).Should().Be(attempt - 1);

            token = await PageTestHelper.GetAntiforgeryTokenAsync(client, challengePath);
            if (attempt == 1)
            {
                using var tokenOnly = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token });
                var queryOnly = QueryHelpers.AddQueryString(challengePath, "Login2FaModel.TwoFactorCode", "abcdef");
                using var queryResponse = await client.PostAsync(queryOnly, tokenOnly);
                queryResponse.StatusCode.Should().Be(HttpStatusCode.OK);
                (await ReadFailureCountAsync(application.Services, email)).Should().Be(0);
            }
            using var challengeForm = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                // Pass the page's length validation without risking a valid TOTP collision.
                ["Login2FaModel.TwoFactorCode"] = "abcdef",
                ["__RequestVerificationToken"] = token
            });
            using var challengeResponse = await client.PostAsync(challengePath, challengeForm);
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
            using var successForm = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token,
                ["Login2FaModel.TwoFactorCode"] = TotpUtils.GenerateTotpCode(authenticatorKey),
            });
            using var successResponse = await client.PostAsync(challengePath, successForm);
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
        token = await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Login);
        using var lockedOutForm = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Email"] = email,
            ["Input.Password"] = credentials.Password,
            ["__RequestVerificationToken"] = token
        });
        using var lockedOutResponse = await client.PostAsync(Get.Page.User.Login, lockedOutForm);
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
        await context.ContainerContext.Postgres.Isolated.ApplyMigrationsAsync();
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, _, authenticatorKey) = await PageTestHelper.CreateMfaUserAsync(manager, credentials);
        (await manager.SetUserNameAsync(user, $"renamed-{Guid.NewGuid():N}")).Succeeded.Should().BeTrue();
        if (mandatory) await PageTestHelper.AddRememberedClientCookieAsync(client, scope.ServiceProvider, user);

        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Login);
        using var loginForm = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Email"] = credentials.EmailAddress,
            ["Input.Password"] = credentials.Password,
            ["Input.ReturnUrl"] = Get.Page.User.Profile.Details,
            ["__RequestVerificationToken"] = token
        });
        using var loginResponse = await client.PostAsync(Get.Page.User.Login, loginForm);
        loginResponse.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        var challengePath = loginResponse.Headers.Location!.OriginalString;
        challengePath.Should().StartWith(Get.Page.User.LoginWith2Fa + "?");
        (await manager.IsInRoleAsync(user, UserRoles.SystemAdmin)).Should().BeFalse();

        // Incomplete MFA principal must render Login without bouncing to Home in a redirect loop.
        using var loginDuringMfa = await client.GetAsync(Get.Page.User.Login);
        loginDuringMfa.StatusCode.Should().Be(HttpStatusCode.OK);
        var info = Get.Endpoint.User.Identity.ManagementController.GetInfo.RoutePattern!;
        using var partial = await client.GetAsync(info);
        partial.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        token = await PageTestHelper.GetAntiforgeryTokenAsync(client, challengePath);
        using var invalidFactor = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Login2FaModel.TwoFactorCode"] = "abcdef",
            ["__RequestVerificationToken"] = token
        });
        using var rejected = await client.PostAsync(challengePath, invalidFactor);
        rejected.StatusCode.Should().Be(HttpStatusCode.OK);
        (await manager.IsInRoleAsync(user, UserRoles.SystemAdmin)).Should().BeFalse();

        var totp = TotpUtils.GenerateTotpCode(authenticatorKey);
        var spacedTotp = $"{totp[..3]} {totp[3..]}";
        using var challengeForm = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Login2FaModel.TwoFactorCode"] = spacedTotp,
            ["Login2FaModel.ReturnUrl"] = Get.Page.User.Profile.Details,
            ["__RequestVerificationToken"] = token
        });
        using var challengeResponse = await client.PostAsync(Get.Page.User.LoginWith2Fa, challengeForm);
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
