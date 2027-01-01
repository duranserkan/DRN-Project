using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Xml.Linq;
using DRN.Framework.Testing.Contexts.Mailpit;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.WebUtilities;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Sample.Controller.Helpers;

public abstract class AuthenticationHelper<TProgram> : AuthenticationHelper where TProgram : DrnProgramBase<TProgram>, IDrnProgram, new()
{
    private static AuthenticatedUserModel? TestUser;
    public static async Task<AuthenticatedUserModel> AuthenticateClientAsync(HttpClient client, AuthenticationEndpoints? startupEndpoints = null)
    {
        if (TestUser != null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestUser.Token);
            return TestUser;
        }

        var credentials = CredentialsProvider.Credentials;
        ArgumentNullException.ThrowIfNull(startupEndpoints);
        TestUser = await AuthenticateClientAsync(client, credentials, startupEndpoints);

        return TestUser;
    }
}

public abstract class AuthenticationHelper
{
    internal static async Task SignInWithSampleCookieAsync(HttpClient client, IServiceProvider services, string pathBase = "")
    {
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (_, credentials, key) = await PageTestHelper.CreateMfaUserAsync(users);
        var identity = Get.Endpoint.User.Identity;
        var loginPath = pathBase + "/" + identity.LoginController.Login.Path().TrimStart('/');
        using var login = await client.PostAsJsonAsync(loginPath + "?useCookies=true", new LoginRequest
        {
            Email = credentials.EmailAddress, Password = credentials.Password, TwoFactorCode = TotpUtils.GenerateTotpCode(key)
        });
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        using var info = await client.GetAsync(pathBase + "/" + identity.ManagementController.GetInfo.Path().TrimStart('/'));
        info.StatusCode.Should().Be(HttpStatusCode.OK, "the MFA cookie must work on a protected Identity endpoint");
    }

    public static async Task<AuthenticatedUserModel> AuthenticateClientAsync(HttpClient client,
        TestUserCredentials credentials,
        AuthenticationEndpoints endpoints)
    {
        var token = await GetAccessTokenAsync(client, credentials, endpoints);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return new AuthenticatedUserModel
        {
            Email = credentials.EmailAddress,
            Username = credentials.Username,
            Password = credentials.Password,
            Token = token
        };
    }

    public static async Task<string> GetAccessTokenAsync(HttpClient client, TestUserCredentials credentials, AuthenticationEndpoints endpoints)
    {
        if (string.IsNullOrWhiteSpace(endpoints.TwoFactorAuthUrl))
            throw ExceptionFor.Validation($"{nameof(endpoints.TwoFactorAuthUrl)} can not be null or whitespace");

        await RegisterUserAsync(client, credentials, endpoints);

        var setupLoginResponse = await client.PostAsJsonAsync(endpoints.LoginUrl, new LoginRequest
        {
            Email = credentials.EmailAddress,
            Password = credentials.Password
        });
        setupLoginResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var setupTokenResponse = await setupLoginResponse.Content.ReadFromJsonAsync<AccessTokenResponse>();
        setupTokenResponse.Should().NotBeNull();
        setupTokenResponse!.AccessToken.Should().NotBeNullOrWhiteSpace();
        setupTokenResponse.RefreshToken.Should().BeEmpty();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", setupTokenResponse.AccessToken);

        var setupResponse = await client.PostAsJsonAsync(endpoints.TwoFactorAuthUrl, new TwoFactorRequest());
        setupResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var twoFactorResponse = await setupResponse.Content.ReadFromJsonAsync<TwoFactorResponse>();
        twoFactorResponse.Should().NotBeNull();
        twoFactorResponse!.SharedKey.Should().NotBeNullOrWhiteSpace();

        var twoFactorCode = endpoints.NextTotp(twoFactorResponse.SharedKey);
        var enableResponse = await client.PostAsJsonAsync(endpoints.TwoFactorAuthUrl, new TwoFactorRequest
        {
            Enable = true,
            TwoFactorCode = twoFactorCode
        });
        enableResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        client.DefaultRequestHeaders.Authorization = null;
        var loginResponse = await client.PostAsJsonAsync(endpoints.LoginUrl, new LoginRequest
        {
            Email = credentials.EmailAddress,
            Password = credentials.Password,
            TwoFactorCode = endpoints.NextTotp(twoFactorResponse.SharedKey)
        });
        loginResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var tokenResponse = await loginResponse.Content.ReadFromJsonAsync<AccessTokenResponse>();
        tokenResponse.Should().NotBeNull();
        tokenResponse!.AccessToken.Should().NotBeNullOrWhiteSpace();

        return tokenResponse.AccessToken;
    }

    public static async Task RegisterUserAsync(HttpClient client, TestUserCredentials credentials, AuthenticationEndpoints endpoints)
    {
        var registration = new RegisterEmailRequest { Email = credentials.EmailAddress };
        using var responseMessage = await client.PostAsJsonAsync(endpoints.RegisterUrl, registration);
        responseMessage.StatusCode.Should().Be(HttpStatusCode.OK);
        var summary = await WaitForRegistrationEmailAsync(endpoints.Inbox, registration.Email);
        var mail = await endpoints.Inbox.GetMessageAsync(summary.Id);
        var body = XElement.Parse($"<body>{mail.Html}</body>");
        var link = new Uri(body.Descendants("a").Single().Attribute("href")!.Value);
        using var confirmed = await PageTestHelper.ConfirmEmailAsync(client, link.PathAndQuery);
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        using var beforeSetup = await client.PostAsJsonAsync(endpoints.LoginUrl,
            new LoginRequest { Email = registration.Email, Password = credentials.Password });
        beforeSetup.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await SetPasswordFromInboxAsync(client, endpoints.Inbox, endpoints.ResetUrl, credentials);
    }

    internal static async Task SetPasswordFromInboxAsync(HttpClient client, MailpitInbox inbox, string resetUrl, TestUserCredentials credentials)
    {
        var summary = await inbox.WaitForMessageAsync(item => item.Subject == "Set or reset your password" &&
            item.To.Any(recipient => recipient.Address == credentials.EmailAddress), TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var message = await inbox.GetMessageAsync(summary.Id);
        var body = XElement.Parse($"<body>{message.Html}</body>");
        if (body.Descendants("a").SingleOrDefault() is { } button)
        {
            await SetPasswordFromLinkAsync(client, new Uri(button.Attribute("href")!.Value), credentials);
            return;
        }

        var code = body.Descendants("pre").Single().Value;
        using var reset = await client.PostAsJsonAsync(resetUrl, new ResetPasswordRequest
        {
            Email = credentials.EmailAddress, NewPassword = credentials.Password, ResetCode = code
        });
        reset.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    internal static async Task SetPasswordFromLinkAsync(HttpClient client, Uri link, TestUserCredentials credentials)
    {
        var html = await client.GetStringAsync(link.PathAndQuery);
        var ticket = QueryHelpers.ParseQuery(link.Query)["ticket"].ToString();
        html.Contains($"value=\"{ticket}\"", StringComparison.Ordinal).Should().BeTrue();
        using var saved = await PageTestHelper.PostFormAsync(client, link.AbsolutePath, new()
        {
            ["Input.Ticket"] = ticket,
            ["Input.NewPassword"] = credentials.Password,
            ["Input.ConfirmPassword"] = credentials.Password
        }, RazorPageForm.ReadAntiforgeryToken(html));
        saved.StatusCode.Should().BeOneOf(HttpStatusCode.SeeOther, HttpStatusCode.OK);
    }

    internal static Task<MailpitMessageSummary> WaitForRegistrationEmailAsync(MailpitInbox inbox, string email) =>
        inbox.WaitForMessageAsync(item => item.To.Any(recipient => recipient.Address == email),
            TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
}

public record AuthenticationEndpoints(MailpitInbox Inbox, string LoginUrl, string RegisterUrl,
    [property: Sensitive(false, Justification = "Two-factor authentication endpoint URL, not credential material.")] string TwoFactorAuthUrl,
    string ResetUrl, Func<string, string> NextTotp)
{
    internal static AuthenticationEndpoints ForSample(MailpitInbox inbox, MfaTestClock clock)
    {
        var identity = Get.Endpoint.User.Identity;
        return new AuthenticationEndpoints(inbox, identity.LoginController.Login.RoutePattern!,
            identity.RegisterController.Register.RoutePattern!, identity.ManagementController.TwoFactorAuth.RoutePattern!,
            identity.PasswordController.Reset.RoutePattern!, clock.Next);
    }
}
