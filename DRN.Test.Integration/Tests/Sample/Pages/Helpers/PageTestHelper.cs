using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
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

internal static partial class PageTestHelper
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
            return await SubmitConfirmationFormAsync(client, form, browser);
        }
    }

    internal static async Task<HttpResponseMessage> SubmitConfirmationFormAsync(HttpClient client, XElement form, bool browser)
    {
        string.Equals((string?)form.Attribute("method"), "post", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
        var action = form.Attribute("action")!.Value;
        action.Contains('?').Should().BeFalse();
        var fields = form.Descendants("input").ToDictionary(input => input.Attribute("name")!.Value, input => input.Attribute("value")!.Value);
        string.IsNullOrWhiteSpace(fields["__RequestVerificationToken"]).Should().BeFalse();
        using var post = new HttpRequestMessage(HttpMethod.Post, action) { Content = new FormUrlEncodedContent(fields) };
        if (browser) post.Headers.Accept.ParseAdd("text/html");
        return await client.SendAsync(post, TestContext.Current.CancellationToken);
    }

    internal static XElement ReadConfirmationForm(string html)
    {
        // The standalone Razor shell is HTML. Only the form fragment is XML-compatible.
        var form = RazorPageForm.ReadForm(html, "name=\"code\"");
        return XElement.Parse($"<form{form.Attributes}>{form.Body}</form>");
    }

    internal static string ReadLink(string html, string label) => WebUtility.HtmlDecode(
        PageLink().Matches(html).Single(match => match.Groups["label"].Value == label).Groups["href"].Value);

    [GeneratedRegex("""<a\b[^>]*\bhref="(?<href>[^"]+)"[^>]*>(?<label>[^<]+)</a>""", RegexOptions.None, 1000)]
    private static partial Regex PageLink();

    // The shared layout also renders live notification outputs with IDs.
    [GeneratedRegex("""<output class="[^"]*">(?<receipt>[^<]+)</output>""", RegexOptions.None, 1000)]
    private static partial Regex Receipt();

    internal static string ReadReceipt(string html) =>
        WebUtility.HtmlDecode(Receipt().Matches(html).Single().Groups["receipt"].Value);

    [GeneratedRegex("""<h1\b[^>]*>.*?</h1>""", RegexOptions.Singleline, 1000)]
    private static partial Regex Heading();

    internal static void AssertPageHeading(string html, string expected)
    {
        var heading = Heading().Matches(html).Single().Value;
        (XElement.Parse(heading).Value.Trim() == expected).Should().BeTrue("expected the heading {0}", expected);
    }

    [GeneratedRegex("""<input\b[^>]*\btype="email"[^>]*>""", RegexOptions.None, 1000)]
    private static partial Regex EmailInput();

    [GeneratedRegex("""<span\b[^>]*\bid="email-error"[^>]*>""", RegexOptions.None, 1000)]
    private static partial Regex EmailError();

    internal static RazorPageForm ReadEmailForm(string html, string name, string autocomplete = "email")
    {
        var form = RazorPageForm.ReadForm(html, $"name=\"{name}\"");
        var input = EmailInput().Matches(form.Body).Single().Value;
        input.Contains($"name=\"{name}\"", StringComparison.Ordinal).Should().BeTrue();
        input.Contains($"autocomplete=\"{autocomplete}\"", StringComparison.Ordinal).Should().BeTrue();
        input.Contains("aria-describedby=\"email-error\"", StringComparison.Ordinal).Should().BeTrue();
        input.Contains("aria-invalid=\"false\"", StringComparison.Ordinal).Should().BeTrue();
        var error = EmailError().Matches(form.Body).Single().Value;
        error.Contains($"data-valmsg-for=\"{name}\"", StringComparison.Ordinal).Should().BeTrue();
        form.Body.Contains("<button type=\"submit\"", StringComparison.Ordinal).Should().BeTrue();
        return form;
    }

    internal readonly record struct EnrollmentForm(string Action, [property: Sensitive] string AntiforgeryToken)
    {
        public override string ToString() => nameof(EnrollmentForm);
    }

    internal static EnrollmentForm ReadEnrollmentForm(string html, string pagePath, bool showsSetupCode)
    {
        // Assert on flags only. The rendered page can contain an MFA secret and antiforgery proof.
        html.Contains("src=\"data:image/png;base64,", StringComparison.Ordinal).Should().Be(showsSetupCode);
        html.Contains("Enter the setup key manually", StringComparison.Ordinal).Should().Be(showsSetupCode);
        html.Contains("name=\"QrCodeVerify.Code\"", StringComparison.Ordinal).Should().Be(showsSetupCode);

        var form = RazorPageForm.ReadForm(html, showsSetupCode ? "Verify code" : "Show setup code");
        var handler = showsSetupCode ? "Verify" : "Start";
        var attributes = XElement.Parse($"<form{form.Attributes}/>");
        var action = (string?)attributes.Attribute("action");
        string.Equals((string?)attributes.Attribute("method"), "post", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
        string.Equals(action, $"{pagePath}?handler={handler}", StringComparison.Ordinal).Should().BeTrue(
            "the {0} action must preserve the enrollment route and path base", handler);
        var body = form.Body;
        body.Contains("type=\"submit\"", StringComparison.Ordinal).Should().BeTrue();
        body.Contains("name=\"QrCodeVerify.Code\"", StringComparison.Ordinal).Should().Be(showsSetupCode);
        return new(action!, RazorPageForm.ReadAntiforgeryToken(body));
    }

    internal static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string path, Dictionary<string, string> fields,
        string? antiforgeryToken = null)
    {
        antiforgeryToken ??= await GetAntiforgeryTokenAsync(client, path);
        return await RazorPageForm.PostAsync(client, path, fields, antiforgeryToken, TestContext.Current.CancellationToken);
    }

    public static void AddStubEmailSender(IServiceCollection services, IEmailSender<SampleUser>? sender = null)
    {
        services.AddSingleton(new SmtpEmailSettings
        {
            FromAddress = "noreply@example.test", Host = "smtp.example.test", Port = 587
        });
        services.AddSingleton(sender ?? Substitute.For<IEmailSender<SampleUser>>());
        AddStubEmailTransport(services);
    }

    internal static void AddStubEmailTransport(IServiceCollection services) =>
        services.AddSingleton(Substitute.For<Microsoft.AspNetCore.Identity.UI.Services.IEmailSender>());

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

    internal static async Task<TUser> CreateConfirmedUserAsync<TUser>(UserManager<TUser> manager, string email, string password)
        where TUser : IdentityUser, new()
    {
        var user = new TUser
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
        return new(user, credentials, await EnableMfaAsync(manager, user));
    }

    internal static async Task<string> EnableMfaAsync<TUser>(UserManager<TUser> manager, TUser user) where TUser : class
    {
        (await manager.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
        (await manager.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();
        var key = await manager.GetAuthenticatorKeyAsync(user);
        string.IsNullOrWhiteSpace(key).Should().BeFalse();
        return key!;
    }

    internal static async Task<string> SignInWithRecoveryCodeAsync(HttpClient client, UserManager<SampleUser> users, MfaUser account)
    {
        var recoveryCode = (await users.GenerateNewTwoFactorRecoveryCodesAsync(account.User, 1))!.Single();
        using var challenge = await SubmitRecoveryCodeAsync(client, account, recoveryCode);
        challenge.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        return recoveryCode;
    }

    internal static async Task<HttpResponseMessage> SubmitRecoveryCodeAsync(HttpClient client, MfaUser account, string recoveryCode)
    {
        using var login = await PostFormAsync(client, Get.Page.User.Login, new()
        {
            ["Input.Email"] = account.Credentials.EmailAddress,
            ["Input.Password"] = account.Credentials.Password
        });
        login.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        var challenge = login.Headers.Location!.OriginalString;
        challenge.Should().StartWith(Get.Page.User.LoginWith2Fa + "?");
        return await PostFormAsync(client, challenge, new()
        {
            ["Login2FaModel.UseRecoveryCode"] = "true",
            ["Login2FaModel.TwoFactorCode"] = recoveryCode
        });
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

    public static Task<string> GetAntiforgeryTokenAsync(HttpClient client, string pagePath) =>
        RazorPageForm.GetAntiforgeryTokenAsync(client, pagePath,
            pagePath.EndsWith(Get.Page.User.Login, StringComparison.Ordinal)
                ? static headers => headers.Add("Sec-Fetch-Site", "same-origin")
                : null, TestContext.Current.CancellationToken);
}
