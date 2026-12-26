using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Xml.Linq;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Testing.Providers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.Net.Http.Headers;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Sample.Pages.Helpers;

internal static class PageTestHelper
{
    internal static Action<IServiceCollection> ConfigureSampleEnvironment(DrnTestContext context, string environment)
    {
        context.AddToConfiguration("Environment", environment);
        context.AddToConfiguration("AllowedHosts", "localhost");
        if (environment == Environments.Development) return services => AddStubEmailSender(services);

        var validation = new SecureKeyAttribute { MinLength = 58 };
        var validationContext = new ValidationContext(context);
        string seed;
        do
        {
            seed = RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_", 64);
        } while (validation.GetValidationResult(seed, validationContext) != ValidationResult.Success);

        var root = context.GetTempPath();
        context.AddToConfiguration("DrnAppFeatures:SeedKey", seed);
        return services =>
        {
            AddStubEmailSender(services);
            // A per-test seed cannot decrypt another host's keys in the shared PostgreSQL database.
            services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(root, "keys")));
        };
    }

    internal static async Task<HttpResponseMessage> ConfirmEmailAsync(HttpClient client, string link, bool browser = false)
    {
        using var get = new HttpRequestMessage(HttpMethod.Get, link);
        if (browser) get.Headers.Accept.ParseAdd("text/html");
        var cancellationToken = TestContext.Current.CancellationToken;
        var preview = await client.SendAsync(get, cancellationToken);
        if (!preview.IsSuccessStatusCode) return preview;
        using (preview)
        {
            var form = ReadConfirmationForm(await preview.Content.ReadAsStringAsync(cancellationToken));
            var action = form.Attribute("action")!.Value;
            action.Should().NotContain("?");
            var fields = form.Descendants("input").ToDictionary(input => input.Attribute("name")!.Value, input => input.Attribute("value")!.Value);
            using var post = new HttpRequestMessage(HttpMethod.Post, action) { Content = new FormUrlEncodedContent(fields) };
            if (browser) post.Headers.Accept.ParseAdd("text/html");
            return await client.SendAsync(post, cancellationToken);
        }
    }

    internal static XElement ReadConfirmationForm(string html)
    {
        // The standalone Razor shell is HTML. Only the form fragment is XML-compatible.
        const string endTag = "</form>";
        var start = html.IndexOf("<form ", StringComparison.Ordinal);
        var end = html.IndexOf(endTag, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0);
        end.Should().BeGreaterThan(start);
        return XElement.Parse(html[start..(end + endTag.Length)]);
    }

    internal static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string path, Dictionary<string, string> fields,
        string? antiforgeryToken = null)
    {
        var values = new Dictionary<string, string>(fields)
        {
            ["__RequestVerificationToken"] = antiforgeryToken ?? await GetAntiforgeryTokenAsync(client, path)
        };
        using var form = new FormUrlEncodedContent(values);
        return await client.PostAsync(path, form, TestContext.Current.CancellationToken);
    }

    public static void AddStubEmailSender(IServiceCollection services, IEmailSender<SampleUser>? sender = null)
    {
        services.AddSingleton(new SmtpEmailSettings
        {
            FromAddress = "noreply@example.test", Host = "smtp.example.test", Port = 587
        });
        services.AddSingleton(sender ?? Substitute.For<IEmailSender<SampleUser>>());
    }

    internal static Task<string> CaptureConfirmationLink(IEmailSender<SampleUser> sender, string email)
    {
        var delivered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        sender.SendConfirmationLinkAsync(Arg.Any<SampleUser>(), email, Arg.Any<string>())
            .Returns(call => { delivered.TrySetResult(call.ArgAt<string>(2)); return Task.CompletedTask; });
        return delivered.Task;
    }

    internal static Task<string> CaptureResetCode(IEmailSender<SampleUser> sender, string email)
    {
        var delivered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        sender.SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), email, Arg.Any<string>())
            .Returns(call => { delivered.TrySetResult(call.ArgAt<string>(2)); return Task.CompletedTask; });
        return delivered.Task;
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

    internal readonly record struct MfaUser([property: Sensitive] SampleUser User, [property: Sensitive] TestUserCredentials Credentials,
        [property: Sensitive] string AuthenticatorKey)
    {
        public override string ToString() => nameof(MfaUser);
    }

    public static async Task<MfaUser> CreateMfaUserAsync(
        UserManager<SampleUser> manager, TestUserCredentials? credentials = null)
    {
        credentials ??= CredentialsProvider.GenerateCredentials();
        var user = await CreateConfirmedUserAsync(manager, credentials.EmailAddress, credentials.Password);
        (await manager.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
        (await manager.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();
        var key = await manager.GetAuthenticatorKeyAsync(user);
        key.Should().NotBeNullOrWhiteSpace();

        return new(user, credentials, key!);
    }

    internal static async Task<string> SignInWithRecoveryCodeAsync(HttpClient client, UserManager<SampleUser> users, MfaUser account)
    {
        var recoveryCode = (await users.GenerateNewTwoFactorRecoveryCodesAsync(account.User, 1))!.Single();
        using var login = await PostFormAsync(client, Get.Page.User.Login, new()
        {
            ["Input.Email"] = account.Credentials.EmailAddress,
            ["Input.Password"] = account.Credentials.Password
        });
        login.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        using var challenge = await PostFormAsync(client, login.Headers.Location!.OriginalString, new()
        {
            ["Login2FaModel.UseRecoveryCode"] = "true",
            ["Login2FaModel.TwoFactorCode"] = recoveryCode
        });
        challenge.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        return recoveryCode;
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
        using var response = await client.GetAsync(pagePath, TestContext.Current.CancellationToken);
        // Confirmation links and form bodies carry credentials.
        response.IsSuccessStatusCode.Should().BeTrue(
            "GET {0} must succeed before extracting an antiforgery token, but returned HTTP {1}",
            response.RequestMessage?.RequestUri?.AbsolutePath, (int)response.StatusCode);
        return ReadAntiforgeryToken(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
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
