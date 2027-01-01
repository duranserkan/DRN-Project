using DRN.Framework.Hosting;
using DRN.Nexus.Hosted;
using DRN.Test.Integration.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace DRN.Test.Integration.Tests.Framework.Hosting;

public class RazorPageRouteTests
{
    // These area views require populated error models. Only the exception renderer can serve them.
    private static RazorSelector Diagnostic(string page) =>
        new("Developer", page, $"/Areas/Developer/Pages{page}.cshtml", "Developer" + page, "mfa", DirectBlocked: true);

    private static RazorSelector Page(string name, string access = "anonymous", string? pattern = null) =>
        new("", name, $"/Pages{name}.cshtml", pattern ?? name[1..], access);

    private static readonly RazorSelector[] Diagnostics =
    [
        Diagnostic("/RuntimeExceptionPage"),
        Diagnostic("/CompilationExceptionPage")
    ];

    private static readonly RazorSelector[] SamplePages =
    [
        .. Diagnostics,
        Page("/HomeAnonymous", pattern: ""),
        Page("/Privacy"),
        Page("/Terms"),
        Page("/Security"),
        Page("/Contact"),
        Page("/Faq"),
        Page("/BadRequest"),
        Page("/AccessDenied"),
        Page("/NotFound"),
        Page("/TooManyRequests"),
        Page("/SomethingWentWrong"),
        Page("/User/Lockout"),
        Page("/Home", "mfa"),
        Page("/User/Register"),
        Page("/User/ConfirmEmail"),
        Page("/User/ConfirmationResult"),
        Page("/User/ResetPassword"),
        Page("/User/ForgotPassword"),
        Page("/User/ResendConfirmationEmail"),
        Page("/User/Login"),
        Page("/User/LoginWith2Fa", "IdentityMfaChallenge"),
        Page("/User/Management/EnableAuthenticator", "IdentityBrowserMfaEnrollment"),
        Page("/User/Logout"),
        Page("/User/Profile/Details", "mfa"),
        Page("/User/Profile/Edit", "mfa"),
        Page("/User/Profile/Picture", "mfa"),
        Page("/System/Setup"),
        Page("/System/RecoverAuthenticator", "roles:SystemAdmin"),
        Page("/Test/Htmx", "TestPagesAccess"),
        Page("/Test/DeveloperView", "DrnDeveloperException")
    ];

    [Theory]
    [IsolatedHostingData("Development")]
    [IsolatedHostingData("Staging")]
    [IsolatedHostingData("Production")]
    public async Task Sample_Should_Expose_The_Expected_Pages_And_Policies(DrnTestContext context, string environment)
    {
        using var scope = TestEnvironment.SetTestContextEnabledScope(true);
        var app = await RazorApplication.StartAsync<SampleProgram>(context, environment, TestContext.Current.CancellationToken);
        app.Services.GetRequiredService<IOptions<DrnPageOptions>>().Value.Confirmation.ResultPage.Should()
            .Be(Get.Page.User.ConfirmationResult);
        RazorPageInventory.Discover(app.Services).Should().BeEquivalentTo(SamplePages);
    }

    [Theory]
    [IsolatedHostingData("Development")]
    [IsolatedHostingData("Staging")]
    [IsolatedHostingData("Production")]
    public async Task Nexus_Should_Expose_Only_The_Shared_Diagnostic_Pages(DrnTestContext context, string environment)
    {
        using var scope = TestEnvironment.SetTestContextEnabledScope(true);
        var app = await RazorApplication.StartAsync<NexusProgram>(context, environment, TestContext.Current.CancellationToken);
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
        routes.Any(route => route.RoutePattern.RawText?.TrimStart('/') == "Api/Status" &&
            route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("GET") == true).Should().BeTrue();
        RazorPageInventory.Discover(app.Services).Should().BeEquivalentTo(Diagnostics);
    }

    [Theory]
    [DataInline(null, "SystemAdmin", null, "roles:SystemAdmin")]
    [DataInline("Review", null, null, "Review")]
    [DataInline("Review", "SystemAdmin", null, "Review|roles:SystemAdmin")]
    [DataInline("Review", "SystemAdmin", "Identity.Application", "Review|roles:SystemAdmin|schemes:Identity.Application")]
    [DataInline("Review", "SystemAdmin", "Identity.Bearer", "Review|roles:SystemAdmin|schemes:Identity.Bearer")]
    [DataInline(null, null, "Identity.Bearer", "default|schemes:Identity.Bearer")]
    public void Access_Should_Keep_Each_Authorization_Field(string? policy, string? roles, string? schemes, string expected)
    {
        var attribute = new AuthorizeAttribute { Policy = policy, Roles = roles, AuthenticationSchemes = schemes };
        var metadata = new EndpointMetadataCollection(attribute);
        RazorPageInventory.Access(metadata, new AuthorizationOptions()).Should().Be(expected);
    }

    [Fact]
    public void Access_Should_Distinguish_Policy_Names_From_Labels_And_Separate_Attributes()
    {
        var metadata = new EndpointMetadataCollection(new AuthorizeAttribute("anonymous"),
            new AuthorizeAttribute("Review+Audit"), new AuthorizeAttribute { Roles = "SystemAdmin" });
        RazorPageInventory.Access(metadata, new AuthorizationOptions()).Should().Be("policy:anonymous+Review%2BAudit+roles:SystemAdmin");
    }
}
