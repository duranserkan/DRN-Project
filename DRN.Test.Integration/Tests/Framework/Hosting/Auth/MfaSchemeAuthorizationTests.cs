using System.Security.Claims;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Integration.Helpers;
using DRN.Test.Utils.Hosting.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class MfaSchemeAuthorizationTests
{
    [Theory]
    [IsolatedHostingData]
    public async Task Selected_Credentials_And_Mfa_Configuration_Are_Isolated_Per_Host(DrnTestContext context)
    {
        using var environment = TestEnvironment.SetTestContextEnabledScope(true);
        using var userClient = context.ApplicationContext.CreateApplication<NonDefaultExemptSchemeTestProgram>().CreateClient();
        var externalHost = context.ApplicationContext.CreateApplication<MfaExemptionPipelineTestProgram>();
        using var externalClient = externalHost.CreateClient();
        var externalServices = externalHost.Services;
        externalServices.GetServices<AuthenticationClaimConfig>().Should().ContainSingle();
        externalServices.GetService<SignInManager<SampleUser>>().Should().BeNull();
        externalServices.GetService<MfaClaimConfig>().Should().BeNull();
        externalServices.GetRequiredService<IOptions<SecurityStampValidatorOptions>>().Value.OnRefreshingPrincipal.Should().BeNull();
        externalServices.GetRequiredService<AuthenticationClaimConfig>().Mfa.ClaimType.Should().Be(MfaPipelineTestValues.MfaClaimType);
        externalServices.GetRequiredService<AuthenticationClaimConfig>().Subject.Type.Should().Be(MfaPipelineTestValues.SubjectClaimType);
        externalServices.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.UserIdClaimType
            .Should().Be(ClaimTypes.NameIdentifier);

        using var password = new HttpRequestMessage(HttpMethod.Get, NonDefaultExemptValues.CookieRoleProtectedPath);
        password.Headers.Add(NonDefaultExemptValues.CookieHeader, "password");
        password.Headers.Add(NonDefaultExemptValues.ApiKeyHeader, "valid-unselected-key");
        using var rejected = await userClient.SendAsync(password);
        rejected.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var keys = new HttpRequestMessage(HttpMethod.Get, NonDefaultExemptValues.SecondApiKeyProtectedPath);
        keys.Headers.Add(NonDefaultExemptValues.ApiKeyHeader, "first");
        keys.Headers.Add(NonDefaultExemptValues.SecondApiKeyHeader, "second");
        keys.Headers.Add(NonDefaultExemptValues.CookieHeader, "password");
        using var selected = await userClient.SendAsync(keys);
        selected.StatusCode.Should().Be(HttpStatusCode.OK);
        (await selected.Content.ReadAsStringAsync()).Should().Be(NonDefaultExemptValues.SecondApiKeyScheme);

        using var missing = new HttpRequestMessage(HttpMethod.Get, NonDefaultExemptValues.SecondApiKeyProtectedPath);
        missing.Headers.Add(NonDefaultExemptValues.ApiKeyHeader, "first");
        using var missingResult = await userClient.SendAsync(missing);
        missingResult.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var external = new HttpRequestMessage(HttpMethod.Get, MfaPipelineTestValues.NamedSchemeProtectedPath);
        external.Headers.Add(MfaPipelineTestValues.CredentialHeader, MfaPipelineTestValues.CompletedCredential);
        using var externalResult = await externalClient.SendAsync(external);
        externalResult.StatusCode.Should().Be(HttpStatusCode.OK);

        using var identity = new HttpRequestMessage(HttpMethod.Get, NonDefaultExemptValues.CookieRoleProtectedPath);
        identity.Headers.Add(NonDefaultExemptValues.CookieHeader, "completed");
        using var identityResult = await userClient.SendAsync(identity);
        identityResult.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [IsolatedHostingData(MfaPipelineTestValues.ProtectedPath)]
    [IsolatedHostingData(MfaPipelineTestValues.RoleProtectedPath)]
    [IsolatedHostingData(MfaPipelineTestValues.NamedSchemeProtectedPath)]
    public async Task Default_Role_And_Named_Policies_Should_Enforce_Mfa_And_Selected_Scheme(DrnTestContext context, string path)
    {
        using var environment = TestEnvironment.SetTestContextEnabledScope(true);
        var application = context.ApplicationContext.CreateApplication<MfaExemptionPipelineTestProgram>();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
        var namedScheme = path == MfaPipelineTestValues.NamedSchemeProtectedPath;
        var requiresRole = path == MfaPipelineTestValues.RoleProtectedPath;
        (string? Credential, HttpStatusCode Expected)[] cases =
        [
            (null, HttpStatusCode.Unauthorized),
            (MfaPipelineTestValues.InvalidCredential, HttpStatusCode.Unauthorized),
            (MfaPipelineTestValues.PasswordCredential, namedScheme ? HttpStatusCode.Forbidden : HttpStatusCode.OK),
            (MfaPipelineTestValues.SetupCredential, HttpStatusCode.Forbidden),
            (MfaPipelineTestValues.SetupAndCompletedCredential, HttpStatusCode.Forbidden),
            (MfaPipelineTestValues.MissingSubjectCredential, HttpStatusCode.Forbidden),
            (MfaPipelineTestValues.ConflictingSubjectCredential, HttpStatusCode.Forbidden),
            (MfaPipelineTestValues.CompletedWithoutRoleCredential, requiresRole ? HttpStatusCode.Forbidden : HttpStatusCode.OK),
            (MfaPipelineTestValues.CompletedCredential, HttpStatusCode.OK)
        ];
        foreach (var (credential, expected) in cases)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (credential != null) request.Headers.Add(MfaPipelineTestValues.CredentialHeader, credential);
            using var response = await client.SendAsync(request);
            response.StatusCode.Should().Be(expected, "path {0} with credential {1}", path, credential ?? "anonymous");
            if (namedScheme && expected == HttpStatusCode.OK)
                (await response.Content.ReadAsStringAsync()).Should().Be(MfaPipelineTestValues.NamedAuthenticationScheme);
        }
    }

    [Theory]
    [IsolatedHostingData(NonDefaultExemptValues.CookieRoleProtectedPath, false, true, HttpStatusCode.Unauthorized)]
    [IsolatedHostingData(NonDefaultExemptValues.CookieRoleProtectedPath, true, false, HttpStatusCode.OK)]
    [IsolatedHostingData(NonDefaultExemptValues.ApiKeyProtectedPath, false, true, HttpStatusCode.OK)]
    [IsolatedHostingData(NonDefaultExemptValues.ApiKeyProtectedPath, true, true, HttpStatusCode.OK)]
    public async Task Non_Default_Exempt_Scheme_Must_Not_Authenticate_Unrelated_Endpoints(
        DrnTestContext context, string path, bool sendCookie, bool sendApiKey, HttpStatusCode expectedStatus)
    {
        using var environment = TestEnvironment.SetTestContextEnabledScope(true);
        using var client = context.ApplicationContext.CreateApplication<NonDefaultExemptSchemeTestProgram>().CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (sendCookie)
            request.Headers.Add(NonDefaultExemptValues.CookieHeader, "cookie-valid");
        if (sendApiKey)
            request.Headers.Add(NonDefaultExemptValues.ApiKeyHeader, "api-key-valid");

        using var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(expectedStatus);
    }
}
