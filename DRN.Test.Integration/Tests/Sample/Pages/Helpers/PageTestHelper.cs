using DRN.Framework.Hosting.Identity;
using DRN.Framework.Testing.Providers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.Net.Http.Headers;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Sample.Pages.Helpers;

internal static class PageTestHelper
{
    internal static string CookieHeader(CookieAuthenticationOptions options, AuthenticationTicket ticket) =>
        $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";

    internal static async Task DrainRegistrationEmailWorkerAsync(IServiceProvider services)
    {
        services.GetRequiredService<RegistrationEmailQueue>().Requests.Complete();
        var worker = services.GetServices<IHostedService>().OfType<RegistrationEmailWorker>().Single();
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    internal static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string path, Dictionary<string, string> fields)
    {
        var values = new Dictionary<string, string>(fields)
        {
            ["__RequestVerificationToken"] = await GetAntiforgeryTokenAsync(client, path)
        };
        using var form = new FormUrlEncodedContent(values);
        return await client.PostAsync(path, form);
    }

    public static void AddStubEmailSender(IServiceCollection services, IEmailSender<SampleUser>? sender = null)
    {
        services.AddSingleton(new SmtpEmailSettings
        {
            FromAddress = "noreply@example.test", Host = "smtp.example.test", Port = 587
        });
        services.AddSingleton(sender ?? Substitute.For<IEmailSender<SampleUser>>());
    }

    internal static async Task<SampleUser> CreateConfirmedUserAsync(UserManager<SampleUser> manager, string email, string password)
    {
        var user = new SampleUser
        {
            UserName = email, Email = email, EmailConfirmed = true, PhoneNumberConfirmed = true
        };
        (await manager.CreateAsync(user, password)).Succeeded.Should().BeTrue();
        return user;
    }

    public static async Task<(SampleUser User, TestUserCredentials Credentials, string AuthenticatorKey)> CreateMfaUserAsync(
        UserManager<SampleUser> manager, TestUserCredentials? credentials = null)
    {
        credentials ??= CredentialsProvider.GenerateCredentials();
        var user = await CreateConfirmedUserAsync(manager, credentials.EmailAddress, credentials.Password);
        (await manager.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
        (await manager.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();
        var key = await manager.GetAuthenticatorKeyAsync(user);
        key.Should().NotBeNullOrWhiteSpace();

        return (user, credentials, key!);
    }

    public static async Task AddRememberedClientCookieAsync(HttpClient client, IServiceProvider services, SampleUser user)
    {
        // Stock Identity creates the same ticket a browser could hold before DRN enforced this policy.
        var signIn = ActivatorUtilities.CreateInstance<SignInManager<SampleUser>>(services);
        var http = new DefaultHttpContext { RequestServices = services };
        signIn.Context = http;
        await signIn.RememberTwoFactorClientAsync(user);
        var cookie = SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.Single()!);
        client.DefaultRequestHeaders.Add(HeaderNames.Cookie, $"{cookie.Name}={cookie.Value}");
    }

    public static async Task<string> GetAntiforgeryTokenAsync(HttpClient client, string pagePath)
    {
        using var response = await client.GetAsync(pagePath);
        var html = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            const int responseLimit = 4096;
            var excerpt = html.Length <= responseLimit ? html : html[..responseLimit] + " [truncated]";
            response.IsSuccessStatusCode.Should().BeTrue(
                "GET {0} must succeed before extracting an antiforgery token, but returned HTTP {1} ({2}). Response: {3}",
                response.RequestMessage?.RequestUri?.ToString() ?? pagePath,
                (int)response.StatusCode, response.ReasonPhrase, excerpt);
        }
        return ReadAntiforgeryToken(html);
    }

    public static string ReadAntiforgeryToken(string html)
    {
        const string tokenName = "__RequestVerificationToken";
        var nameIndex = html.IndexOf($"name=\"{tokenName}\"", StringComparison.Ordinal);
        nameIndex.Should().BeGreaterThanOrEqualTo(0);

        const string valuePrefix = "value=\"";
        var valueIndex = html.IndexOf(valuePrefix, nameIndex, StringComparison.Ordinal);
        valueIndex.Should().BeGreaterThanOrEqualTo(0);
        valueIndex += valuePrefix.Length;

        var valueEndIndex = html.IndexOf('"', valueIndex);
        valueEndIndex.Should().BeGreaterThan(valueIndex);

        var token = html[valueIndex..valueEndIndex];
        token.Should().NotBeNullOrWhiteSpace();

        return token;
    }
}
