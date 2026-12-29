using System.Buffers.Text;
using System.Net.Http.Json;
using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Consent;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Extensions;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Data.Encodings;
using DRN.Test.Integration.Helpers;
using DRN.Test.Utils.Hosting.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class AuthenticationConfigurationTests
{
    [Theory]
    [IsolatedHostingData]
    public async Task Startup_Without_Identity_Should_Skip_Confirmation_Validation(DrnTestContext context)
    {
        using var testEnvironment = TestEnvironment.SetTestContextEnabledScope(true);
        const string missingPage = "/Missing/ConfirmationResult";
        var application = context.ApplicationContext.CreateApplication<AuthenticationConfigurationTestProgram>(builder =>
            builder.ConfigureServices(services =>
                services.Configure<DrnPageOptions>(options => options.Confirmation.ResultPage = missingPage)));

        using var client = application.CreateClient();
        using var response = await client.GetAsync(AuthenticationConfigurationTestProgram.Root + "/anonymous");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        application.Services.GetRequiredService<IOptions<DrnPageOptions>>().Value.Confirmation.ResultPage.Should().Be(missingPage);
        application.Services.GetServices<IDrnStartupCheck>().OfType<IdentityConfirmationStartupCheck>().Should().BeEmpty();
        application.Services.GetServices<IHostedService>().OfType<IdentityConfirmationStartupCheck>().Should().BeEmpty();
    }

    [Theory]
    [IsolatedHostingData(true)]
    [IsolatedHostingData(false)]
    public async Task Mfa_Navigation_Without_Identity_Should_Only_Redirect_Configured_Paths(DrnTestContext context, bool enabled)
    {
        using var testEnvironment = TestEnvironment.SetTestContextEnabledScope(true);
        context.AddToConfiguration(AuthenticationConfigurationTestProgram.ModeKey, "single");
        const string page = AuthenticationConfigurationTestProgram.Root + "/protected";
        const string apiPath = AuthenticationConfigurationTestProgram.Root + "/api";
        const string exemptPath = AuthenticationConfigurationTestProgram.Root + "/exempt";
        var application = context.ApplicationContext.CreateApplication<AuthenticationConfigurationTestProgram>(builder =>
            builder.ConfigureServices(services =>
            {
                services.Configure<DrnPageOptions>(options =>
                {
                    options.MfaRedirection.Enabled = enabled;
                    options.MfaRedirection.MfaSetupUrl = "/setup";
                    options.MfaRedirection.MfaLoginUrl = "/challenge";
                    options.MfaRedirection.LoginUrl = "/login";
                    options.MfaRedirection.LogoutUrl = "/logout";
                });
                services.PostConfigure<DrnPageOptions>(options => options.AppPages = [page, apiPath, exemptPath]);
            }));
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add(AuthenticationConfigurationTestProgram.CredentialHeader, "plain");

        using var browser = await client.GetAsync(page);
        browser.StatusCode.Should().Be(enabled ? HttpStatusCode.SeeOther : HttpStatusCode.Forbidden);
        (browser.Headers.Location?.OriginalString).Should().Be(enabled ? "/login" : null);
        browser.Headers.Contains("X-Protected-Endpoint").Should().BeFalse();

        using var api = await client.GetAsync(AuthenticationConfigurationTestProgram.Root + "/fallback");
        api.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        api.Headers.Location.Should().BeNull();
        api.Headers.Contains("X-Protected-Endpoint").Should().BeFalse();

        using var collision = await client.GetAsync(apiPath);
        collision.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        collision.Headers.Location.Should().BeNull();
        collision.Headers.Contains("X-Protected-Endpoint").Should().BeFalse();

        using var exempt = await client.GetAsync(exemptPath);
        exempt.StatusCode.Should().Be(HttpStatusCode.OK);
        exempt.Headers.Contains("X-Protected-Endpoint").Should().BeTrue();

        client.DefaultRequestHeaders.Remove(AuthenticationConfigurationTestProgram.CredentialHeader);
        using var challenge = await client.GetAsync(apiPath);
        challenge.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        challenge.Headers.Location.Should().BeNull();
        challenge.Headers.Contains("X-Protected-Endpoint").Should().BeFalse();
    }

    [Theory]
    [IsolatedHostingData("implicit", 0, null)]
    [IsolatedHostingData("services-only", 0, null)]
    [IsolatedHostingData("single", 1, AuthenticationConfigurationTestProgram.FirstScheme)]
    [IsolatedHostingData("multiple", 2, null)]
    [IsolatedHostingData("default", 2, AuthenticationConfigurationTestProgram.FirstScheme)]
    [IsolatedHostingData("authenticate-only", 2, AuthenticationConfigurationTestProgram.FirstScheme)]
    public async Task Startup_And_Anonymous_Endpoints_Should_Not_Require_Identity_Or_A_Default_Scheme(
        DrnTestContext context, string mode, int schemeCount, string? authenticateScheme)
    {
        using var testEnvironment = TestEnvironment.SetTestContextEnabledScope(true);
        context.AddToConfiguration(AuthenticationConfigurationTestProgram.ModeKey, mode);
        var application = context.ApplicationContext.CreateApplication<AuthenticationConfigurationTestProgram>();
        using var client = application.CreateClient();
        client.DefaultRequestHeaders.Add(AuthenticationConfigurationTestProgram.CredentialHeader, "mfa");
        using var response = await client.GetAsync(AuthenticationConfigurationTestProgram.Root + "/anonymous");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("anonymous");
        response.Headers.GetValues("X-After-Authentication").Should().Equal(authenticateScheme == null ? "anonymous" : "authenticated");
        var schemes = application.Services.GetRequiredService<IAuthenticationSchemeProvider>();
        (await schemes.GetAllSchemesAsync()).Should().HaveCount(schemeCount);
        ((await schemes.GetDefaultAuthenticateSchemeAsync())?.Name).Should().Be(authenticateScheme);
        var expectedChallenge = mode is "single" or "default" ? AuthenticationConfigurationTestProgram.FirstScheme : null;
        ((await schemes.GetDefaultChallengeSchemeAsync())?.Name).Should().Be(expectedChallenge);
        ((await schemes.GetDefaultForbidSchemeAsync())?.Name).Should().Be(expectedChallenge);

        using var scope = application.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IAuthenticationService>().Should().NotBeNull();
        scope.ServiceProvider.GetService<ISecurityStampValidator>().Should().BeNull();
        scope.ServiceProvider.GetRequiredService<IOptions<SecurityStampValidatorOptions>>().Value.OnRefreshingPrincipal
            .Should().BeNull();
        var authorization = application.Services.GetRequiredService<IOptions<AuthorizationOptions>>().Value;
        authorization.DefaultPolicy.Requirements.Should().Contain(requirement => requirement is MfaRequirement);
        authorization.FallbackPolicy!.Requirements.Should().Contain(requirement => requirement is MfaRequirement);
        application.Services.GetRequiredService<ConfigurationExceptionRecorder>().Exceptions.Should().BeEmpty();
    }

    [Theory]
    [IsolatedHostingData("single", "protected", "", HttpStatusCode.Unauthorized)]
    [IsolatedHostingData("single", "protected", "plain", HttpStatusCode.Forbidden)]
    [IsolatedHostingData("single", "protected", "mfa", HttpStatusCode.OK)]
    [IsolatedHostingData("single", "fallback", "", HttpStatusCode.Unauthorized)]
    [IsolatedHostingData("single", "fallback", "plain", HttpStatusCode.Forbidden)]
    [IsolatedHostingData("single", "fallback", "mfa", HttpStatusCode.OK)]
    [IsolatedHostingData("default", "protected", "", HttpStatusCode.Unauthorized)]
    [IsolatedHostingData("default", "protected", "plain", HttpStatusCode.Forbidden)]
    [IsolatedHostingData("default", "protected", "mfa", HttpStatusCode.OK)]
    [IsolatedHostingData("multiple", "selected", "", HttpStatusCode.Unauthorized)]
    [IsolatedHostingData("multiple", "selected", "plain", HttpStatusCode.Forbidden)]
    [IsolatedHostingData("multiple", "selected", "mfa", HttpStatusCode.OK)]
    public async Task NonIdentity_Schemes_Should_Preserve_Mfa_And_Use_The_Effective_Scheme(
        DrnTestContext context, string mode, string endpoint, string credential, HttpStatusCode expected)
    {
        using var testEnvironment = TestEnvironment.SetTestContextEnabledScope(true);
        context.AddToConfiguration(AuthenticationConfigurationTestProgram.ModeKey, mode);
        var application = context.ApplicationContext.CreateApplication<AuthenticationConfigurationTestProgram>();
        using var client = application.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, AuthenticationConfigurationTestProgram.Root + "/" + endpoint);
        if (credential.Length > 0) request.Headers.Add(AuthenticationConfigurationTestProgram.CredentialHeader, credential);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(expected);
        response.Headers.GetValues("X-Before-Authentication").Should().Equal("anonymous");
        response.Headers.GetValues("X-After-Authentication").Should().Equal(
            mode != "multiple" && credential.Length > 0 ? "authenticated" : "anonymous");
        var scheme = endpoint == "selected" ? AuthenticationConfigurationTestProgram.SecondScheme : AuthenticationConfigurationTestProgram.FirstScheme;
        if (expected == HttpStatusCode.OK)
            (await response.Content.ReadAsStringAsync()).Should().Be($"{scheme}|regression-user|True");
        else
        {
            response.Headers.GetValues(expected == HttpStatusCode.Unauthorized ? "X-Challenge-Scheme" : "X-Forbid-Scheme")
                .Should().Equal(scheme);
            response.Headers.Contains("X-Protected-Endpoint").Should().BeFalse();
        }
        application.Services.GetRequiredService<ConfigurationExceptionRecorder>().Exceptions.Should().BeEmpty();
    }

    [Theory]
    [IsolatedHostingData("implicit", "protected", "", "DefaultChallengeScheme")]
    [IsolatedHostingData("implicit", "fallback", "", "DefaultChallengeScheme")]
    [IsolatedHostingData("services-only", "protected", "", "DefaultChallengeScheme")]
    [IsolatedHostingData("multiple", "protected", "", "DefaultChallengeScheme")]
    [IsolatedHostingData("multiple", "protected", "mfa", "DefaultChallengeScheme")]
    [IsolatedHostingData("authenticate-only", "protected", "plain", "DefaultForbidScheme")]
    public async Task Missing_Scheme_Selection_Should_Fail_Closed_With_An_Actionable_Server_Diagnostic(
        DrnTestContext context, string mode, string endpoint, string credential, string missingDefault)
    {
        using var testEnvironment = TestEnvironment.SetTestContextEnabledScope(true);
        context.AddToConfiguration(AuthenticationConfigurationTestProgram.ModeKey, mode);
        var application = context.ApplicationContext.CreateApplication<AuthenticationConfigurationTestProgram>();
        using var client = application.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, AuthenticationConfigurationTestProgram.Root + "/" + endpoint);
        if (credential.Length > 0) request.Headers.Add(AuthenticationConfigurationTestProgram.CredentialHeader, credential);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Headers.Contains("X-Protected-Endpoint").Should().BeFalse();
        var exception = application.Services.GetRequiredService<ConfigurationExceptionRecorder>().Exceptions.Should().ContainSingle().Which;
        exception.Should().BeOfType<InvalidOperationException>();
        exception.Message.Should().Contain(missingDefault).And.Contain("AddAuthentication");
        (await response.Content.ReadAsStringAsync()).Should().NotBe(
            $"{AuthenticationConfigurationTestProgram.FirstScheme}|regression-user|True");
    }

    [Theory]
    [IsolatedHostingData]
    public async Task Only_Full_Browser_Consent_Should_Allow_Nonessential_Cookies(DrnTestContext context)
    {
        using var testEnvironment = TestEnvironment.SetTestContextEnabledScope(true);
        var application = context.ApplicationContext.CreateApplication<AuthenticationConfigurationTestProgram>();
        using var client = application.CreateClient(new() { HandleCookies = false });
        var settings = application.Services.GetRequiredService<IAppSettings>();
        var consentName = settings.GetCookieName("CookieConsent");
        var essentialName = settings.GetCookieName("Essential");
        var preferencesName = settings.GetCookieName("Preferences");

        await CheckAsync(null, null, null);
        await CheckAsync("invalid!", null, null);
        await CheckAsync(ConsentCookie.DefaultValue.Encode(), null, null);
        await CheckAsync(Base64Url.EncodeToString("""{"AnalyticsConsent":false,"MarketingConsent":false}"""u8), false, false);
        await CheckAsync(Base64Url.EncodeToString("""{"AnalyticsConsent":true,"MarketingConsent":false}"""u8), true, false);
        await CheckAsync(Base64Url.EncodeToString("""{"MarketingConsent":true,"AnalyticsConsent":true}"""u8), true, true);
        await CheckAsync(Base64Url.EncodeToString("""{"AnalyticsConsent":true,"MarketingConsent":true}"""u8), true, true, canTrack: true);

        async Task CheckAsync(string? consent, bool? analytics, bool? marketing, bool canTrack = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, AuthenticationConfigurationTestProgram.Root + "/cookies");
            if (consent != null)
                request.Headers.Add(HeaderNames.Cookie, $"{consentName}={consent}");
            using var response = await client.SendAsync(request);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var choices = await response.Content.ReadFromJsonAsync<ConsentCookieValues>();
            choices!.AnalyticsConsent.Should().Be(analytics);
            choices.MarketingConsent.Should().Be(marketing);
            var cookies = SetCookieHeaderValue.ParseList(response.Headers.GetValues(HeaderNames.SetCookie).ToArray());
            cookies.All(cookie => cookie.SameSite == Microsoft.Net.Http.Headers.SameSiteMode.Strict).Should().BeTrue();
            cookies.Should().ContainSingle(c => c.Name.Value == essentialName)
                .Which.Path.Value.Should().Be(AuthenticationConfigurationTestProgram.Root);
            cookies.Any(c => c.Name.Value == preferencesName).Should().Be(canTrack);
        }
    }

    [Theory]
    [IsolatedHostingData("anonymous")]
    [IsolatedHostingData("self")]
    [IsolatedHostingData("inline")]
    public async Task Security_Header_Customization_Should_Reach_Default_And_Named_Policy_Responses(
        DrnTestContext context, string endpoint)
    {
        using var testEnvironment = TestEnvironment.SetTestContextEnabledScope(true);
        var application = context.ApplicationContext.CreateApplication<AuthenticationConfigurationTestProgram>();
        using var client = application.CreateClient();

        using var response = await client.GetAsync(AuthenticationConfigurationTestProgram.Root + "/" + endpoint);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("X-Program-Customization").Should().Equal("preserved");
        response.CspDirectives().Should().Contain("manifest-src 'none'")
            .And.Contain(endpoint == "anonymous" ? "media-src 'none'" : "media-src 'self'");
        var scriptPolicy = response.ScriptSource();
        if (endpoint == "inline") scriptPolicy.Should().Be("script-src 'self' 'unsafe-inline'");
        if (endpoint == "self") scriptPolicy.Should().Be("script-src 'self'");
        if (endpoint == "anonymous") scriptPolicy.Should().Contain("'nonce-");
    }
}
