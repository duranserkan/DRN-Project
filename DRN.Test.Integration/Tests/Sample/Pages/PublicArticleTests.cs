using DRN.Test.Integration.Tests.Sample.Pages.Helpers;

namespace DRN.Test.Integration.Tests.Sample.Pages;

public class PublicArticleTests
{
    [Theory]
    [DataInline]
    public async Task Public_Articles_Should_Render_Directly_And_Link_To_The_Next_Action(DrnTestContext context)
    {
        using var client = await context.ApplicationContext.CreateClientAsync<SampleProgram>(
            clientOptions: new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        var root = Get.Page.Root;
        await CheckArticleAsync(root.Terms, "Terms", "account information, cookie choices and notification history", root.Privacy);
        await CheckArticleAsync(root.Privacy, "Privacy", "contact the site administrator", root.Contact);
        await CheckArticleAsync(root.Contact, "Contact", "report it privately to the project maintainer", root.Security);
        await CheckArticleAsync(root.Security, "Security", "request a reset link", Get.Page.User.ForgotPassword);
        await CheckArticleAsync(root.Faq, "Frequently asked questions", "request another confirmation email",
            Get.Page.User.ResendConfirmationEmail);

        async Task CheckArticleAsync(string path, string heading, string link, string destination)
        {
            using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);
            response.StatusCode.Should().Be(HttpStatusCode.OK, "the article at {0} must render directly", path);
            response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
            var html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            PageTestHelper.AssertPageHeading(html, heading);
            PageTestHelper.ReadLink(html, link).Should().Be(destination);
        }
    }
}
