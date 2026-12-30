using System.Net.Http.Headers;
using System.Net.Http.Json;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class MfaAccountLockoutTests
{
    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Repeating_Setup_Password_Must_Not_Replenish_Enrollment_Attempts(DrnTestContext context, bool finish)
    {
        PageTestHelper.AddStubEmailTransport(context.ServiceCollection);
        var clock = new MfaTestClock();
        using var client = await clock.CreateClientAsync<SampleProgram>(context);
        var app = context.ApplicationContext.GetCreatedApplication<SampleProgram>()!;
        var credentials = CredentialsProvider.GenerateCredentials();
        var login = new LoginRequest { Email = credentials.EmailAddress, Password = credentials.Password };
        var loginUrl = Get.Endpoint.User.Identity.LoginController.Login.RoutePattern!;
        var url = Get.Endpoint.User.Identity.ManagementController.TwoFactorAuth.RoutePattern!;
        using var seed = app.Services.CreateScope();
        var users = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var user = await PageTestHelper.CreateConfirmedUserAsync(users, login.Email, login.Password);
        var threshold = users.Options.Lockout.MaxFailedAccessAttempts;
        string? originalStamp = null;
        string? key = null;
        for (var attempt = 1; attempt <= threshold; attempt++)
        {
            client.DefaultRequestHeaders.Authorization = null;
            using var setup = await client.PostAsJsonAsync(loginUrl, login);
            setup.EnsureSuccessStatusCode();
            var token = (await setup.Content.ReadFromJsonAsync<AccessTokenResponse>())!;
            token.RefreshToken.Should().BeEmpty();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            using var status = await client.PostAsJsonAsync(url, new TwoFactorRequest());
            status.EnsureSuccessStatusCode();
            var currentKey = (await status.Content.ReadFromJsonAsync<TwoFactorResponse>())!.SharedKey;
            key ??= currentKey;
            (currentKey == key).Should().BeTrue();
            if (attempt == 1)
            {
                using var provisioned = app.Services.CreateScope();
                var accounts = provisioned.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
                originalStamp = (await accounts.FindByIdAsync(user.Id))!.SecurityStamp;
            }
            var valid = finish && attempt == threshold;
            using var result = await client.PostAsJsonAsync(url,
                new TwoFactorRequest { Enable = true, TwoFactorCode = valid ? clock.Next(key) : "12x" });
            result.StatusCode.Should().Be(valid ? HttpStatusCode.OK : HttpStatusCode.BadRequest);
            if (!valid) await ProblemDetailsAssertions.AssertValidationErrorAsync(result, "InvalidTwoFactorCode");
            using var check = app.Services.CreateScope();
            var manager = check.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var persisted = (await manager.FindByIdAsync(user.Id))!;
            (persisted.SecurityStamp != originalStamp).Should().Be(valid);
            persisted.TwoFactorEnabled.Should().Be(valid);
            persisted.AccessFailedCount.Should().Be(attempt == threshold ? 0 : attempt);
            (await manager.IsLockedOutAsync(persisted)).Should().Be(!finish && attempt == threshold);
        }
    }

    [Theory]
    [DataInline]
    public async Task Recovery_Code_Login_Failures_Should_Lock_Out_Account_And_Preserve_Valid_Recovery_Code(DrnTestContext context)
    {
        using var client = await context.ApplicationContext.CreateClientAsync<SampleProgram>();
        var app = context.ApplicationContext.GetCreatedApplication<SampleProgram>()!;
        var loginUrl = Get.Endpoint.User.Identity.LoginController.Login.RoutePattern!;
        string userId;
        TestUserCredentials credentials;
        string recoveryCode;
        int failureLimit;
        using (var seedScope = app.Services.CreateScope())
        {
            var manager = seedScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            failureLimit = manager.Options.Lockout.MaxFailedAccessAttempts;
            failureLimit.Should().Be(5);
            var (user, userCredentials, _) = await PageTestHelper.CreateMfaUserAsync(manager);
            userId = user.Id;
            credentials = userCredentials;
            recoveryCode = (await manager.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        }

        for (var attempt = 1; attempt <= failureLimit; attempt++)
        {
            using var failed = await client.PostAsJsonAsync(loginUrl, new LoginRequest
            {
                Email = credentials.EmailAddress,
                Password = credentials.Password,
                TwoFactorRecoveryCode = "INVALID-CODE"
            });
            failed.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            using var checkScope = app.Services.CreateScope();
            var checkManager = checkScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var persisted = (await checkManager.FindByIdAsync(userId))!;
            (await checkManager.IsLockedOutAsync(persisted)).Should().Be(attempt == failureLimit);
        }

        using var lockedValidAttempt = await client.PostAsJsonAsync(loginUrl, new LoginRequest
        {
            Email = credentials.EmailAddress,
            Password = credentials.Password,
            TwoFactorRecoveryCode = recoveryCode
        });
        lockedValidAttempt.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var verifyScope = app.Services.CreateScope();
        var verifyManager = verifyScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var lockedUser = (await verifyManager.FindByIdAsync(userId))!;
        (await verifyManager.IsLockedOutAsync(lockedUser)).Should().BeTrue();
        (await verifyManager.CountRecoveryCodesAsync(lockedUser)).Should().Be(1);
    }
}
