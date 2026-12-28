using DRN.Framework.Hosting.Endpoints;
using DRN.Test.Integration.Helpers;
using DRN.Test.Utils.Hosting;
using DRN.Test.Utils.Hosting.Auth;

namespace DRN.Test.Integration.Tests.Framework.Hosting;

public class CspIntegrationTests
{
    [Theory]
    [IsolatedHostingData]
    public async Task Named_Policies_Should_Stay_Local_To_Their_Host(DrnTestContext context)
    {
        using var environment = TestEnvironment.SetTestContextEnabledScope(true);
        context.AddToConfiguration("DrnDevelopmentSettings:SkipValidation", "true");
        using var custom = context.ApplicationContext.CreateApplication<AuthenticationConfigurationTestProgram>().CreateClient();
        using var standard = context.ApplicationContext.CreateApplication<CspTestProgram>().CreateClient();

        using var self = await custom.GetAsync(AuthenticationConfigurationTestProgram.Root + "/self");
        using var other = await standard.GetAsync($"/?policy={CspFor.CspPolicySelf}");
        self.StatusCode.Should().Be(HttpStatusCode.OK);
        other.StatusCode.Should().Be(HttpStatusCode.OK);
        self.ScriptSource().Should().Be("script-src 'self'");
        other.ScriptSource().Should().Be("script-src 'self'");
        self.Headers.GetValues("X-Program-Customization").Should().Equal("preserved");
        other.Headers.Contains("X-Program-Customization").Should().BeFalse();

        const string path = AuthenticationConfigurationTestProgram.Root + "/reports";
        using var first = await custom.GetAsync(path);
        using var second = await custom.GetAsync(path);
        using var unknown = await standard.GetAsync($"/?policy={AuthenticationConfigurationTestProgram.ReportsPolicy}");
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        unknown.StatusCode.Should().Be(HttpStatusCode.OK);
        first.Headers.GetValues("X-Program-Customization").Should().Equal("preserved");
        first.CspDirectives().Should().Contain("frame-src 'self'")
            .And.Contain("manifest-src 'none'").And.Contain("media-src 'none'");
        second.CspDirectives().Should().Contain("frame-src 'self'");
        unknown.CspDirectives().Should().NotContain("frame-src 'self'")
            .And.Contain("manifest-src 'self'").And.Contain("media-src 'self'");
        var firstScript = first.ScriptSource();
        firstScript.Should().StartWith("script-src 'nonce-");
        second.ScriptSource().Should().StartWith("script-src 'nonce-").And.NotBe(firstScript);
        unknown.ScriptSource().Should().StartWith("script-src 'nonce-");
    }

    [Theory]
    [IsolatedHostingData]
    public async Task Request_Input_Should_Not_Select_A_Policy_Or_Reuse_A_Nonce(DrnTestContext context)
    {
        using var environment = TestEnvironment.SetTestContextEnabledScope(true);
        using var client = context.ApplicationContext.CreateApplication<AuthenticationConfigurationTestProgram>().CreateClient();
        const string path = AuthenticationConfigurationTestProgram.Root + "/anonymous";
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{path}?policy={CspFor.CspPolicyInline}");
        request.Headers.Add(CspFor.CspPolicyName, CspFor.CspPolicyInline);
        request.Headers.Add("Cookie", $"{CspFor.CspPolicyName}={CspFor.CspPolicyInline}");

        using var first = await client.SendAsync(request);
        using var second = await client.GetAsync(path);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstScript = first.ScriptSource();
        firstScript.Should().StartWith("script-src 'nonce-").And.NotContain("'unsafe-inline'");
        second.ScriptSource().Should().StartWith("script-src 'nonce-").And.NotBe(firstScript);
    }

    [Theory]
    [IsolatedHostingData]
    public async Task Application_Rendered_404_Should_Keep_Its_Selected_Policy(DrnTestContext context)
    {
        using var environment = TestEnvironment.SetTestContextEnabledScope(true);
        context.AddToConfiguration("DrnDevelopmentSettings:SkipValidation", "true");
        using var client = context.ApplicationContext.CreateApplication<CspTestProgram>().CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/application-error");
        request.Headers.Accept.ParseAdd("text/html");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().Be("<h1>Application error</h1>");
        response.ScriptSource().Should().Be("script-src 'self'");
    }

    [Theory]
    [DataInline(null, HttpStatusCode.Unauthorized)]
    [DataInline("password", HttpStatusCode.Forbidden)]
    [DataInline("mfa", HttpStatusCode.OK)]
    public async Task Swagger_UI_Should_Enforce_Fallback_Authorization_Despite_Anonymous_CatchAll(
        DrnTestContext context, string? credential, HttpStatusCode expected)
    {
        context.AddToConfiguration("DrnDevelopmentSettings:SkipValidation", "true");
        using var client = await context.ApplicationContext.CreateClientAsync<CspTestProgram>(
            clientOptions: new() { AllowAutoRedirect = false });
        if (credential is not null)
            client.DefaultRequestHeaders.Add(NonDefaultExemptValues.CookieHeader, credential);

        foreach (var path in new[] { "/swagger/index.html", "/swagger/swagger-ui-bundle.js", "/swagger/swagger-ui.css" })
        {
            using var response = await client.GetAsync(path);
            response.StatusCode.Should().Be(expected);
            AssertSwaggerCsp(response);
        }
    }

    [Theory]
    [DataInline("/swagger/index.html", null, true)]
    [DataInline("/Swagger/index.html", null, true)]
    [DataInline("/swagger-ui", null, false)]
    [DataInline("/docs/swagger", null, false)]
    [DataInline("/", null, false)]
    [DataInline("/", CspFor.CspPolicySelf, false)]
    [DataInline("/", CspFor.CspPolicyInline, false)]
    [DataInline("/", "unknown-policy", false)]
    [DataInline("/", "", false)]
    [DataInline("/", CspFor.CspPolicySwagger, false)]
    [DataInline("/swagger/policy-probe", CspFor.CspPolicyInline, true)]
    public async Task Security_Policies_Should_Select_Default_Named_And_Swagger_Policies(
        DrnTestContext context, string path, string? policyName, bool isSwagger)
    {
        context.AddToConfiguration("DrnDevelopmentSettings:SkipValidation", "true");
        using var client = await context.ApplicationContext.CreateClientAsync<CspTestProgram>();
        var requestPath = policyName == null ? path : $"{path}?policy={policyName}";
        client.DefaultRequestHeaders.Add(NonDefaultExemptValues.CookieHeader, "mfa");
        using var response = await client.GetAsync(requestPath);
        response.EnsureSuccessStatusCode();
        var directives = response.CspDirectives();
        var styleSrc = directives.Single(value => value.StartsWith("style-src ", StringComparison.Ordinal));
        var scriptSrc = directives.Single(value => value.StartsWith("script-src ", StringComparison.Ordinal));
        directives.Should().Contain("default-src 'none'")
            .And.Contain("object-src 'none'").And.Contain("script-src-attr 'none'");

        if (isSwagger)
            styleSrc.Should().Be("style-src 'self' 'unsafe-inline'");
        else
            styleSrc.Should().Contain("'self'").And.Contain("'nonce-").And.NotContain("'unsafe-inline'");

        if (isSwagger || policyName == CspFor.CspPolicySelf)
            scriptSrc.Should().Be("script-src 'self'");
        else if (policyName == CspFor.CspPolicyInline)
            scriptSrc.Should().Be("script-src 'self' 'unsafe-inline'");
        else
        {
            scriptSrc.Should().StartWith("script-src 'nonce-").And.NotContain("'self'").And.NotContain("'unsafe-inline'");
            var nonceSource = scriptSrc["script-src ".Length..];
            styleSrc.Should().Contain(nonceSource);
        }
    }

    [Theory]
    [DataInline]
    public async Task Named_Swagger_Policy_Replacement_Should_Not_Affect_Other_Policies(DrnTestContext context)
    {
        context.AddToConfiguration("DrnDevelopmentSettings:SkipValidation", "true");
        context.AddToConfiguration(CspTestProgram.ReplaceSwaggerPolicyKey, "true");
        using var client = await context.ApplicationContext.CreateClientAsync<CspTestProgram>();

        client.DefaultRequestHeaders.Add(NonDefaultExemptValues.CookieHeader, "mfa");
        using var swagger = await client.GetAsync("/swagger/index.html");
        swagger.EnsureSuccessStatusCode();
        swagger.ScriptSource().Should().Be("script-src 'none'");

        using var self = await client.GetAsync($"/?policy={CspFor.CspPolicySelf}");
        self.EnsureSuccessStatusCode();
        self.ScriptSource().Should().Be("script-src 'self'");

        using var inline = await client.GetAsync($"/?policy={CspFor.CspPolicyInline}");
        inline.EnsureSuccessStatusCode();
        inline.ScriptSource().Should().Be("script-src 'self' 'unsafe-inline'");

        using var fallback = await client.GetAsync("/");
        fallback.EnsureSuccessStatusCode();
        fallback.ScriptSource().Should().StartWith("script-src 'nonce-");
    }

    [Theory]
    [DataInline("swagger")]
    [DataInline("docs/swagger")]
    [DataInline("swagger-ui")]
    [DataInline("api-docs")]
    public async Task Swagger_Document_Should_Allow_Inline_Styles_And_Preserve_Caching(DrnTestContext context, string routePrefix)
    {
        context.AddToConfiguration("DrnDevelopmentSettings:SkipValidation", "true");
        context.AddToConfiguration(CspTestProgram.SwaggerRoutePrefixKey, routePrefix);
        using var client = await context.ApplicationContext.CreateClientAsync<CspTestProgram>();
        var documentPath = $"/{routePrefix}/index.html";
        client.DefaultRequestHeaders.Add(NonDefaultExemptValues.CookieHeader, "mfa");
        using var first = await client.GetAsync(documentPath);
        first.EnsureSuccessStatusCode();
        var html = await first.Content.ReadAsStringAsync();
        AssertSwaggerCsp(first);
        html.Should().Contain("Custom API docs").And.Contain("content=\"preserved\"")
            .And.Contain("swagger-ui-bundle.js").And.NotContain("nonce=").And.NotContain("Reflect.apply");
        first.Headers.CacheControl!.MaxAge.Should().Be(TimeSpan.FromHours(1));
        first.Headers.CacheControl.NoStore.Should().BeFalse();

        using var request = new HttpRequestMessage(HttpMethod.Get, documentPath);
        request.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var second = await client.SendAsync(request);
        second.StatusCode.Should().Be(HttpStatusCode.NotModified);
        second.CspHeader().Should().Be(first.CspHeader());

        const string applicationPath = "/application-page";
        using var fallback = await client.GetAsync(applicationPath);
        fallback.EnsureSuccessStatusCode();
        fallback.CspHeader().Should()
            .Contain("script-src 'nonce-").And.Contain("style-src 'self' 'nonce-");

        using var inline = await client.GetAsync($"{applicationPath}?policy={CspFor.CspPolicyInline}");
        inline.EnsureSuccessStatusCode();
        inline.CspHeader().Should()
            .Contain("script-src 'self' 'unsafe-inline'").And.Contain("style-src 'self' 'nonce-");

        if (routePrefix.Length > 0)
        {
            using var outside = await client.GetAsync($"/{routePrefix}-other");
            outside.EnsureSuccessStatusCode();
            outside.ScriptSource().Should().StartWith("script-src 'nonce-");
        }
    }

    [Theory]
    [DataInline("/docs", "/docs")]
    [DataInline("/docs", "/docs/")]
    [DataInline("docs/", "/docs")]
    [DataInline("docs/", "/docs/")]
    [DataInline("/docs/", "/docs")]
    [DataInline("/docs/", "/docs/")]
    public async Task Swagger_Padded_Prefix_Should_Redirect_To_Document_With_Swagger_Csp(
        DrnTestContext context, string routePrefix, string requestPath)
    {
        context.AddToConfiguration("DrnDevelopmentSettings:SkipValidation", "true");
        context.AddToConfiguration(CspTestProgram.SwaggerRoutePrefixKey, routePrefix);
        using var client = await context.ApplicationContext.CreateClientAsync<CspTestProgram>(
            clientOptions: new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add(NonDefaultExemptValues.CookieHeader, "mfa");

        using var redirect = await client.GetAsync(requestPath);
        redirect.StatusCode.Should().Be(HttpStatusCode.MovedPermanently);
        var documentUri = new Uri(new Uri(client.BaseAddress!, requestPath), redirect.Headers.Location!);
        documentUri.AbsolutePath.Should().Be("/docs/index.html");
        AssertSwaggerCsp(redirect);

        using var document = await client.GetAsync(documentUri);
        document.EnsureSuccessStatusCode();
        (await document.Content.ReadAsStringAsync()).Should().Contain("Custom API docs").And.Contain("swagger-ui-bundle.js");
        document.CspHeader().Should().Be(redirect.CspHeader());
    }

    [Theory]
    [DataInline("/swagger/index.html")]
    [DataInline("/docs/swagger/index.html")]
    public async Task Disabled_Swagger_Should_Retain_Default_Csp(DrnTestContext context, string path)
    {
        context.AddToConfiguration("DrnDevelopmentSettings:SkipValidation", "true");
        context.AddToConfiguration(CspTestProgram.DisableSwaggerKey, "true");
        using var client = await context.ApplicationContext.CreateClientAsync<CspTestProgram>();
        using var response = await client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        response.CspHeader().Should()
            .Contain("script-src 'nonce-").And.Contain("style-src 'self' 'nonce-");
    }

    private static void AssertSwaggerCsp(HttpResponseMessage response) =>
        response.CspDirectives().Should().Contain("style-src 'self' 'unsafe-inline'").And.Contain("script-src 'self'");
}
