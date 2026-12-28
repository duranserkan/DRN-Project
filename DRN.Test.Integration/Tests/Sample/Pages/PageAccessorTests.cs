using System.Text.RegularExpressions;
using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Razor.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Sample.Domain.SampleIdentity.Users;

namespace DRN.Test.Integration.Tests.Sample.Pages;

public partial class PageAccessorTests
{
    [Theory]
    [DataInline]
    public async Task Generated_Page_Identities_Should_Cover_The_Samples_Compiled_Mvc_Pages(DrnTestContext context)
    {
        var application = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<SampleProgram>();
        var services = application.Services;
        // Referenced libraries contribute MVC descriptors but are not Sample generator inputs.
        var files = typeof(SampleProgram).Assembly.GetCustomAttributes<RazorCompiledItemAttribute>()
            .Select(item => item.Identifier).ToHashSet(StringComparer.Ordinal);
        var expected = services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
            .OfType<PageActionDescriptor>()
            .Where(page => files.Contains(page.RelativePath))
            .Select(page => (Area: page.AreaName ?? string.Empty, Name: page.ViewEnginePath))
            .Distinct().ToArray();
        expected.Should().Contain((string.Empty, "/HomeAnonymous"));

        // These authored shortcuts are not Razor identities. Preserve Area before projecting the flat collection.
        (string Area, string Name)[] shortcuts = [(string.Empty, "/"), (string.Empty, "/Swagger")];
        var members = ReadAccessors(Get.Page).ToArray();
        members.Should().BeEquivalentTo(expected.Concat(shortcuts));
        var flattened = expected.Concat(shortcuts).Select(item => item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Get.Page.All.Should().BeEquivalentTo(flattened);
        services.GetRequiredService<IOptions<DrnPageOptions>>().Value.AppPages.Should().BeEquivalentTo(flattened);
        services.GetRequiredService<LinkGenerator>().GetPathByPage("/HomeAnonymous").Should().Be("/");
    }

    private static IEnumerable<(string Area, string Name)> ReadAccessors(object root)
    {
        foreach (var property in root.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!typeof(PageForBase).IsAssignableFrom(property.PropertyType)) continue;
            var group = (PageForBase)property.GetValue(root)!;
            var area = group.GetType().GetField("Area", BindingFlags.Public | BindingFlags.Static)?.GetRawConstantValue() as string;
            foreach (var name in group.GetPages())
                yield return (area ?? string.Empty, name);
            foreach (var child in ReadAccessors(group))
                yield return child;
        }
    }

    [Theory]
    [DataInline("/security/enroll", "/security/enroll")]
    [DataInline("/güvenlik/doğrula", "/g%C3%BCvenlik/do%C4%9Frula")]
    public async Task Inferred_Enrollment_Alias_Should_Reach_The_Handler_Under_PathBase(
        DrnTestContext context, string enrollment, string expectedUrl)
    {
        const string prefix = "/gateway";
        var profile = Get.Page.User.Profile.Details;
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services =>
            {
                PageTestHelper.AddStubEmailSender(services);
                services.AddSingleton<IStartupFilter>(new PathBaseStartupFilter(prefix));
                services.Configure<RazorPagesOptions>(options =>
                    options.Conventions.AddPageRoute(Get.Page.User.Management.EnableAuthenticator, enrollment.TrimStart('/')));
                services.PostConfigure<DrnPageOptions>(options => options.AppPages = [profile, enrollment]);
            }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var credentials = CredentialsProvider.GenerateCredentials();
        await PageTestHelper.CreateConfirmedUserAsync(users, credentials.EmailAddress, credentials.Password);
        using var login = await PageTestHelper.PostFormAsync(client, prefix + Get.Page.User.Login, new()
        {
            ["Input.Email"] = credentials.EmailAddress,
            ["Input.Password"] = credentials.Password
        });
        login.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        login.Headers.Location!.OriginalString.Should().Be(prefix + expectedUrl);

        using var redirect = await client.GetAsync(prefix + profile);
        redirect.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        redirect.Headers.Location!.OriginalString.Should().Be(prefix + expectedUrl);
        var cancellation = TestContext.Current.CancellationToken;
        using var destination = await client.GetAsync(redirect.Headers.Location, cancellation);
        destination.StatusCode.Should().Be(HttpStatusCode.OK);
        var pagePath = prefix + expectedUrl;
        var preview = await destination.Content.ReadAsStringAsync(cancellation);
        var start = PageTestHelper.ReadEnrollmentForm(preview, pagePath, showsSetupCode: false);
        ManualSetupKey().IsMatch(preview).Should().BeFalse();
        using var setup = await PageTestHelper.PostFormAsync(client, start.Action, [], start.AntiforgeryToken);
        setup.StatusCode.Should().Be(HttpStatusCode.OK);
        setup.Headers.CacheControl!.NoStore.Should().BeTrue();
        var setupHtml = await setup.Content.ReadAsStringAsync(cancellation);
        var verify = PageTestHelper.ReadEnrollmentForm(setupHtml, pagePath, showsSetupCode: true);

        var key = ManualSetupKey().Matches(setupHtml).Single().Groups["key"].Value.Replace(" ", string.Empty, StringComparison.Ordinal);
        using var completed = await PageTestHelper.PostFormAsync(client, verify.Action, new()
        {
            ["QrCodeVerify.Code"] = TotpUtils.GenerateTotpCode(key)
        }, verify.AntiforgeryToken);
        completed.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await completed.Content.ReadAsStringAsync(cancellation);
        result.Contains("Save these recovery codes", StringComparison.Ordinal).Should().BeTrue();
    }

    [GeneratedRegex("""<code\b[^>]*>(?<key>[A-Za-z2-7 ]+)</code>""", RegexOptions.None, 1000)]
    private static partial Regex ManualSetupKey();

    [Theory]
    [DataInline("User/Profile/Details")]
    [DataInline("user/management/enableauthenticator")]
    public async Task Mapped_Enrollment_Must_Not_Reuse_An_Inbound_Only_Route(DrnTestContext context, string alias)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services =>
            {
                PageTestHelper.AddStubEmailSender(services);
                services.Configure<RazorPagesOptions>(options =>
                {
                    options.Conventions.AddPageRoute("/User/Profile/Details", "account/details");
                    options.Conventions.AddPageRoute("/User/Management/EnableAuthenticator", alias);
                });
            }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        Action start = () => application.CreateClient();
        start.Should().Throw<ConfigurationException>().WithMessage($"*/{alias}*MfaSetupUrl*");
    }
}
