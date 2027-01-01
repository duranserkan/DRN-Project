using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;

namespace DRN.Test.Integration.Tests.Sample.Pages.User;

public partial class ProfilePageTests
{
    [Theory]
    [DataInline]
    public async Task Profile_Form_Should_Require_Posted_Slim_UI_And_Revoke_The_Session_On_Phone_Change(DrnTestContext context)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var app = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<SampleProgram>();
        using var client = app.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = await PageTestHelper.CreateMfaUserAsync(users);
        await PageTestHelper.SignInWithRecoveryCodeAsync(client, users, account);

        var details = await client.GetStringAsync(Get.Page.User.Profile.Details, cancellationToken);
        var email = EmailRow().Matches(details).Single().Groups["email"];
        email.ValueSpan.SequenceEqual(HtmlEncoder.Default.Encode(account.Credentials.EmailAddress)).Should().BeTrue();

        var path = Get.Page.User.Profile.Edit;
        var html = await client.GetStringAsync(path, cancellationToken);
        var form = RazorPageForm.ReadForm(html, "name=\"Input.SlimUI\"");
        var attributes = form.Attributes;
        attributes.Contains("method=\"post\"", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
        if (attributes.Contains("action=", StringComparison.OrdinalIgnoreCase))
            attributes.Contains($"action=\"{path}\"", StringComparison.Ordinal).Should().BeTrue();
        var body = form.Body;
        body.Contains("name=\"Input.PhoneNumber\"", StringComparison.Ordinal).Should().BeTrue();
        var token = RazorPageForm.ReadAntiforgeryToken(body);
        const string phone = "+12025550101";
        var fields = new Dictionary<string, string> { ["Input.PhoneNumber"] = phone };
        using var incomplete = await PageTestHelper.PostFormAsync(client, path + "?Input.SlimUI=true", fields, token);
        incomplete.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        fields["Input.SlimUI"] = "true";
        fields["Input.Email"] = "overpost@example.test";
        fields["Input.PhoneNumberConfirmed"] = "true";
        using var saved = await PageTestHelper.PostFormAsync(client, path, fields, token);
        saved.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        saved.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Login);
        using var protectedPage = await client.GetAsync(path, cancellationToken);
        protectedPage.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        protectedPage.Headers.Location!.OriginalString.Should().StartWith(Get.Page.User.Login + "?");

        using var verify = app.Services.CreateScope();
        var reader = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var stored = await reader.FindByIdAsync(account.User.Id);
        Assert.NotNull(stored);
        stored.Email.Should().Be(account.Credentials.EmailAddress);
        stored.PhoneNumber.Should().Be(phone);
        stored.PhoneNumberConfirmed.Should().BeFalse();
        (await reader.GetClaimsAsync(stored)).Should().ContainSingle(claim => claim.Type == UserClaims.SlimUI && claim.Value == bool.TrueString);
    }

    [GeneratedRegex("""<dt\b[^>]*>Email address</dt>\s*<dd\b[^>]*>(?<email>[^<]+)</dd>""", RegexOptions.None, 1000)]
    private static partial Regex EmailRow();
}
