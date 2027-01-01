using System.Net.Http.Json;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Sample.Infra.Databases.SampleIdentity;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class IdentityPageLockoutTests
{
    [Theory]
    [DataInline]
    public async Task Failed_Challenge_Save_Should_Allow_Retry_And_Api_Replays_Should_Lock_The_Browser_Session(DrnTestContext context)
    {
        var clock = new MfaTestClock();
        var fault = new ReplaySaveFailure { Armed = true };
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            clock.Register(services);
            services.ConfigureDbContext<SampleIdentityContext>(options => options.AddInterceptors(fault));
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        using var browser = application.CreateClient(new() { AllowAutoRedirect = false });
        using var seed = application.Services.CreateScope();
        var users = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, credentials, key) = await PageTestHelper.CreateMfaUserAsync(users);
        (await users.AccessFailedAsync(user)).Succeeded.Should().BeTrue();
        var email = credentials.EmailAddress;
        using var login = await PageTestHelper.PostFormAsync(browser, Get.Page.User.Login, new()
        {
            ["Input.Email"] = email, ["Input.Password"] = credentials.Password
        });
        login.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        var challenge = login.Headers.Location!.OriginalString;
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(browser, challenge);
        var code = clock.Next(key);
        var fields = new Dictionary<string, string> { ["Login2FaModel.TwoFactorCode"] = code };
        using var failed = await PageTestHelper.PostFormAsync(browser, challenge, fields, token);
        failed.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        fault.Interrupted.Should().BeTrue();
        (await ReadFailureCountAsync(application.Services, email)).Should().Be(1);
        var info = Get.Endpoint.User.Identity.ManagementController.GetInfo.RoutePattern!;
        using var partial = await browser.GetAsync(info, TestContext.Current.CancellationToken);
        partial.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var retry = await PageTestHelper.PostFormAsync(browser, challenge, fields, token);
        retry.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        (await ReadFailureCountAsync(application.Services, email)).Should().Be(0);
        using var signedIn = await browser.GetAsync(info, TestContext.Current.CancellationToken);
        signedIn.StatusCode.Should().Be(HttpStatusCode.OK);

        using var api = application.CreateClient(new() { HandleCookies = false });
        var replay = new LoginRequest { Email = email, Password = credentials.Password, TwoFactorCode = code.Insert(3, "-") };
        var threshold = users.Options.Lockout.MaxFailedAccessAttempts;
        for (var attempt = 1; attempt <= threshold; attempt++)
        {
            using var denied = await api.PostAsJsonAsync(Get.Endpoint.User.Identity.LoginController.Login.RoutePattern!, replay);
            denied.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            using var check = application.Services.CreateScope();
            var manager = check.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var account = (await manager.FindByIdAsync(user.Id))!;
            account.AccessFailedCount.Should().Be(attempt == threshold ? 0 : attempt);
            (await manager.IsLockedOutAsync(account)).Should().Be(attempt == threshold);
        }
        using var revoked = await browser.GetAsync(info, TestContext.Current.CancellationToken);
        revoked.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [DataInline]
    public async Task Recovery_Code_Replacement_Should_End_The_Local_Session_When_SignOut_Is_Forwarded(DrnTestContext context)
    {
        PageTestHelper.AddStubEmailTransport(context.ServiceCollection);
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services => services.ConfigureApplicationCookie(cookie =>
                cookie.ForwardSignOut = IdentityConstants.ExternalScheme)));
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = await PageTestHelper.CreateMfaUserAsync(users);
        var recoveryCode = await PageTestHelper.SignInWithRecoveryCodeAsync(client, users, account);
        var info = Get.Endpoint.User.Identity.ManagementController.GetInfo.RoutePattern!;
        using var before = await client.GetAsync(info, TestContext.Current.CancellationToken);
        before.StatusCode.Should().Be(HttpStatusCode.OK);
        var enrollment = Get.Page.User.Management.EnableAuthenticator;
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, enrollment);
        var verify = enrollment + "?handler=Verify";
        using var denied = await PageTestHelper.PostFormAsync(client, verify, new() { ["QrCodeVerify.Code"] = recoveryCode }, token);
        denied.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadFailureCountAsync(application.Services, account.Credentials.EmailAddress)).Should().Be(1);
        using var replacement = await PageTestHelper.PostFormAsync(client, verify, new()
        {
            ["QrCodeVerify.Code"] = TotpUtils.GenerateTotpCode(account.AuthenticatorKey)
        }, token);
        replacement.StatusCode.Should().Be(HttpStatusCode.OK);
        replacement.Headers.CacheControl!.NoStore.Should().BeTrue();
        (await ReadFailureCountAsync(application.Services, account.Credentials.EmailAddress)).Should().Be(0);
        using var after = await client.GetAsync(info, TestContext.Current.CancellationToken);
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
        string? challengePath = null;
        var invalidAttempts = completeMfa ? failureLimit - 1 : failureLimit;
        var passwordFields = new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = credentials.Password };

        for (var attempt = 1; attempt <= invalidAttempts; attempt++)
        {
            using var loginResponse = await PageTestHelper.PostFormAsync(client, Get.Page.User.Login, passwordFields, token);
            loginResponse.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            challengePath = loginResponse.Headers.Location!.OriginalString;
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
                (await ReadFailureCountAsync(application.Services, email)).Should().Be(attempt);
            }
            else
            {
                challengeResponse.StatusCode.Should().Be(HttpStatusCode.SeeOther);
                using var verify = application.Services.CreateScope();
                var users = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
                var locked = await users.FindByIdAsync(user.Id);
                locked.Should().NotBeNull();
                (await users.IsLockedOutAsync(locked)).Should().BeTrue();
            }
        }

        if (completeMfa)
        {
            using var successResponse = await PageTestHelper.PostFormAsync(client, challengePath!, new()
            {
                ["Login2FaModel.TwoFactorCode"] = TotpUtils.GenerateTotpCode(authenticatorKey)
            }, token);
            successResponse.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            (await ReadFailureCountAsync(application.Services, email)).Should().Be(0);
        }

        using var info = await client.GetAsync(Get.Endpoint.User.Identity.ManagementController.GetInfo.RoutePattern!,
            TestContext.Current.CancellationToken);
        info.StatusCode.Should().Be(completeMfa ? HttpStatusCode.OK : HttpStatusCode.Unauthorized);
        if (completeMfa) return;

        // Lockout signed out the partial MFA principal, so acquire a fresh anonymous antiforgery token.
        using var lockedOutResponse = await PageTestHelper.PostFormAsync(client, Get.Page.User.Login, passwordFields);
        lockedOutResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await lockedOutResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain("Invalid login attempt.");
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
