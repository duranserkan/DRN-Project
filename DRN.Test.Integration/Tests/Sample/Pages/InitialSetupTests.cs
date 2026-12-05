using System.Net.Http.Json;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Sample.Domain.SampleIdentity.Users;

namespace DRN.Test.Integration.Tests.Sample.Pages;

public class InitialSetupTests
{
    [Theory]
    [DataInline(false, true, true)]
    [DataInline(false, true, false)]
    [DataInline(false, false, true)]
    [DataInline(true, true, true)]
    public async Task First_Admin_Is_Granted_Once_On_Confirmed_Mfa_Sign_In(DrnTestContext context, bool requirePhone,
        bool configured, bool useCookies)
    {
        context.AddToConfiguration("Identity:RequireConfirmedPhoneNumber", requirePhone.ToString());
        var credentials = CredentialsProvider.GenerateCredentials();
        context.AddToConfiguration("Identity:InitialSystemAdminEmail", configured ? credentials.EmailAddress.ToUpperInvariant() : "");
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        string? confirmationLink = null;
        sender.SendConfirmationLinkAsync(Arg.Any<SampleUser>(), credentials.EmailAddress, Arg.Do<string>(link => confirmationLink = link))
            .Returns(Task.CompletedTask);
        var app = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services => PageTestHelper.AddStubEmailSender(services, sender)));
        await context.ContainerContext.Postgres.Isolated.ApplyMigrationsAsync();
        using var client = app.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        var identity = Get.Endpoint.User.Identity;
        var loginUrl = identity.LoginController.Login.RoutePattern + "?useCookies=true";
        if (configured && useCookies)
        {
            var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.System.Setup);
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Input.Email"] = credentials.EmailAddress,
                ["Input.Password"] = credentials.Password,
                ["Input.ConfirmPassword"] = credentials.Password,
                ["__RequestVerificationToken"] = token
            });
            using var registered = await client.PostAsync(Get.Page.System.Setup, form);
            registered.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            registered.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Login);
        }
        else
        {
            using var registered = await client.PostAsJsonAsync(identity.RegisterController.Register.RoutePattern,
                new RegisterRequest { Email = credentials.EmailAddress, Password = credentials.Password });
            registered.StatusCode.Should().Be(HttpStatusCode.OK);
        }
        var login = new LoginRequest { Email = credentials.EmailAddress, Password = credentials.Password };
        using var unconfirmed = await client.PostAsJsonAsync(loginUrl, login);
        unconfirmed.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        confirmationLink.Should().NotBeNullOrEmpty();
        using var confirmed = await client.GetAsync(new Uri(WebUtility.HtmlDecode(confirmationLink!)).PathAndQuery);
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);

        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        (await users.GetUsersInRoleAsync(UserRoles.SystemAdmin)).Should().BeEmpty();
        using var beginEnrollment = await client.PostAsJsonAsync(loginUrl, login);
        if (requirePhone)
        {
            beginEnrollment.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await users.GetUsersInRoleAsync(UserRoles.SystemAdmin)).Should().BeEmpty();
            return;
        }
        beginEnrollment.StatusCode.Should().Be(HttpStatusCode.OK);

        var factorUrl = identity.ManagementController.TwoFactorAuth.RoutePattern;
        using var factor = await client.PostAsJsonAsync(factorUrl, new TwoFactorRequest());
        factor.EnsureSuccessStatusCode();
        var key = (await factor.Content.ReadFromJsonAsync<TwoFactorResponse>())!.SharedKey;
        using var enrolled = await client.PostAsJsonAsync(factorUrl,
            new TwoFactorRequest { Enable = true, TwoFactorCode = TotpUtils.GenerateTotpCode(key) });
        enrolled.EnsureSuccessStatusCode();
        var (_, otherCredentials, otherKey) = await PageTestHelper.CreateMfaUserAsync(users);
        using var other = app.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        using var otherLogin = await other.PostAsJsonAsync(loginUrl, new LoginRequest
        {
            Email = otherCredentials.EmailAddress, Password = otherCredentials.Password, TwoFactorCode = TotpUtils.GenerateTotpCode(otherKey)
        });
        otherLogin.StatusCode.Should().Be(HttpStatusCode.OK);
        (await users.GetUsersInRoleAsync(UserRoles.SystemAdmin)).Should().BeEmpty();

        var mfaLogin = new LoginRequest
        {
            Email = credentials.EmailAddress, Password = credentials.Password, TwoFactorCode = TotpUtils.GenerateTotpCode(key)
        };
        var finalLoginUrl = useCookies ? loginUrl : identity.LoginController.Login.RoutePattern!;
        using var signedIn = await client.PostAsJsonAsync(finalLoginUrl, mfaLogin);
        signedIn.EnsureSuccessStatusCode();
        (await TicketHasAdminRoleAsync(signedIn, app.Services, useCookies)).Should().Be(configured);
        if (!configured)
        {
            (await users.GetUsersInRoleAsync(UserRoles.SystemAdmin)).Should().BeEmpty();
            return;
        }
        (await users.GetUsersInRoleAsync(UserRoles.SystemAdmin)).Should().ContainSingle().Which.Email.Should().Be(credentials.EmailAddress);
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var role = await roles.FindByNameAsync(UserRoles.SystemAdmin);
        (await roles.DeleteAsync(role!)).Succeeded.Should().BeTrue();

        using var laterSignIn = await client.PostAsJsonAsync(finalLoginUrl, new LoginRequest
        {
            Email = credentials.EmailAddress, Password = credentials.Password, TwoFactorCode = TotpUtils.GenerateTotpCode(key)
        });
        laterSignIn.EnsureSuccessStatusCode();
        (await TicketHasAdminRoleAsync(laterSignIn, app.Services, useCookies)).Should().BeFalse();
        (await roles.RoleExistsAsync(UserRoles.SystemAdmin)).Should().BeFalse();
        using var closed = await client.GetAsync(Get.Page.System.Setup);
        closed.Headers.Location!.OriginalString.Should().Be(Get.Page.Root.Home);
    }

    private static async Task<bool> TicketHasAdminRoleAsync(HttpResponseMessage response, IServiceProvider services, bool useCookies)
    {
        if (useCookies)
        {
            var options = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
            var cookies = SetCookieHeaderValue.ParseList(response.Headers.GetValues(HeaderNames.SetCookie).ToArray());
            var cookie = cookies.Single(item => item.Name.Value == options.Cookie.Name);
            return options.TicketDataFormat.Unprotect(cookie.Value.Value!)!.Principal.IsInRole(UserRoles.SystemAdmin);
        }

        var tokens = await response.Content.ReadFromJsonAsync<AccessTokenResponse>();
        var bearer = services.GetRequiredService<IOptionsMonitor<BearerTokenOptions>>().Get(IdentityConstants.BearerScheme);
        return bearer.BearerTokenProtector.Unprotect(tokens!.AccessToken)!.Principal.IsInRole(UserRoles.SystemAdmin);
    }
}
