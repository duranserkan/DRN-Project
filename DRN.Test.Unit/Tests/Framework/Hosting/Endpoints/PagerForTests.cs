using DRN.Framework.Hosting;
using DRN.Framework.Hosting.DrnProgram.Configurators;
using DRN.Framework.Hosting.Endpoints;
using DRN.Test.Utils.Hosting.Auth;
using DRN.Test.Utils.Hosting.Auth.Helpers.PageFor;
using Microsoft.Extensions.Options;
using Sample.Hosted;
using Sample.Hosted.Helpers;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Endpoints;

public class PagerForTests
{
    [Fact]
    public void Programs_In_One_Assembly_Should_Resolve_Their_Own_Generated_Page_Roots()
    {
        var assembly = typeof(AuthenticationConfigurationTestProgram).Assembly;
        var first = assembly.GetCustomAttribute<HostedPagesAttribute<AuthenticationConfigurationTestProgram>>();
        var second = assembly.GetCustomAttribute<HostedPagesAttribute<MfaExemptionPipelineTestProgram>>();
        first.Should().BeOfType<HostedPagesAttribute<AuthenticationConfigurationTestProgram, AuthenticationConfigurationTestPageFor>>();
        second.Should().BeOfType<HostedPagesAttribute<MfaExemptionPipelineTestProgram, MfaExemptionPipelineTestPageFor>>();

        var firstHost = new ServiceCollection();
        var secondHost = new ServiceCollection();
        DrnPageConfigurator.Register<AuthenticationConfigurationTestProgram>(firstHost, _ => { });
        DrnPageConfigurator.Register<MfaExemptionPipelineTestProgram>(secondHost, pages => pages.AppPages = ["/chosen"]);
        using var firstProvider = firstHost.BuildServiceProvider();
        using var secondProvider = secondHost.BuildServiceProvider();
        firstProvider.GetRequiredService<IOptions<DrnPageOptions>>().Value.AppPages.Should().BeSameAs(first!.Pages);
        secondProvider.GetRequiredService<IOptions<DrnPageOptions>>().Value.AppPages.Should().Equal("/chosen");
        second!.Pages.Should().NotContain("/chosen");
    }

    [Fact]
    public void AppPages_Should_Match_The_Full_Generated_Collection_Before_And_After_Configuration()
    {
        var services = new ServiceCollection();
        DrnPageConfigurator.Register<SampleProgram>(services, options =>
        {
            options.AppPages.Should().BeEquivalentTo(Get.Page.All);
            options.AppPages.Should().Contain("/").And.Contain("/Swagger").And.Contain("/HomeAnonymous");
        });
        using var provider = services.BuildServiceProvider();

        var pages = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value.AppPages;
        pages.Should().BeSameAs(Get.Page.All);
        Get.Page.All.Contains("/homeanonymous").Should().BeTrue();
        if (pages is ICollection<string> collection)
            collection.IsReadOnly.Should().BeTrue();
    }

    [Fact]
    public void Overriding_AppPages_Should_Leave_The_Generated_Collection_Intact()
    {
        var services = new ServiceCollection();
        DrnPageConfigurator.Register<SampleProgram>(services, options => options.AppPages = ["/custom"]);
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IOptions<DrnPageOptions>>().Value.AppPages.Should().Equal("/custom");
        Get.Page.All.Should().Contain(Get.Page.User.Login).And.Contain(Get.Page.User.Logout);
    }

    [Fact]
    public void PageFor_Should_Keep_Authored_Shortcuts_Separate_From_Razor_Identities()
    {
        // HomeAnonymous uses @page "/", but MVC still addresses it by page identity.
        Get.Page.Root.HomeAnonymous.Should().Be("/HomeAnonymous");
        Get.Page.Root.Root.Should().Be("/");
        Get.Page.Root.Swagger.Should().Be("/Swagger");
        Get.Page.Asset.FaviconUrl.Should().Be("/images/100.jpeg");
        Get.Page.All.Should().NotContain(Get.Page.Asset.FaviconUrl);
    }
}
