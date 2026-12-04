using System.Net.Http.Json;
using System.Text;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class IdentityEndpointsIntegrationTests
{
    [Theory]
    [DataInline]
    public async Task Password_Endpoints_Should_Allow_Anonymous_Access_And_Return_ValidationProblemDetails(DrnTestContext context)
    {
        using var client = await context.ApplicationContext.CreateClientAsync<SampleProgram>(
            clientOptions: new() { AllowAutoRedirect = false });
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

        using var resetResponse = await client.PostAsJsonAsync(resetUrl, new ResetPasswordRequest
        {
            Email = $"missing-{Guid.NewGuid():N}@example.com",
            ResetCode = "invalid-code",
            NewPassword = CredentialsProvider.Credentials.Password
        });
        using var resetProblem = await ProblemDetailsAssertions.ReadProblemAsync(resetResponse, 400);
        resetProblem.RootElement.GetProperty("errors").TryGetProperty("InvalidToken", out _).Should().BeTrue();

        using var protectedResponse = await client.GetAsync(Get.Endpoint.User.Identity.ManagementController.GetInfo.RoutePattern!);
        protectedResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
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
}
