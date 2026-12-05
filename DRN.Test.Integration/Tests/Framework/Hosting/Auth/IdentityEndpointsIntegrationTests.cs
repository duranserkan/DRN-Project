using System.Net.Http.Json;
using System.Text;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class IdentityEndpointsIntegrationTests
{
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
        var application = context.ApplicationContext.CreateApplication<SampleProgram>();
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var credentials = CredentialsProvider.GenerateCredentials();
        var user = new SampleUser { UserName = credentials.EmailAddress, Email = credentials.EmailAddress };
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
