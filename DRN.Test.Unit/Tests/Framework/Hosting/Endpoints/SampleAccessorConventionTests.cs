using DRN.Framework.Hosting.Endpoints;
using Sample.Hosted.Helpers;
using Sample.Hosted.Helpers.EndpointFor;
using Sample.Hosted.Helpers.PageFor;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Endpoints;

public class SampleAccessorConventionTests
{
    [Theory]
    [DataInlineUnit(Get.Csp.SelfPolicy, CspFor.CspPolicySelf)]
    [DataInlineUnit(Get.Csp.InlinePolicy, CspFor.CspPolicyInline)]
    [DataInlineUnit(Get.Csp.SwaggerPolicy, CspFor.CspPolicySwagger)]
    public void Sample_Csp_Constants_Should_Match_Hosting_Policy_Names(string samplePolicy, string hostingPolicy)
        => samplePolicy.Should().Be(hostingPolicy);

    [Fact]
    public void Get_Should_Reuse_The_Generated_Collections_And_Cached_Package_Versions()
    {
        Get.Page.Should().BeSameAs(SamplePageFor.PageCollection);
        Get.Endpoint.Should().BeSameAs(SampleEndpointFor.EndpointCollection);
        Get.PackageVersions.Should().BeSameAs(PackageVersions.Instance);
    }

    [Fact]
    public void Sample_Accessors_Should_Preserve_Paths_Types_And_Legacy_Routes()
    {
        var endpoint = new SampleEndpointFor();

        endpoint.QA.Should().BeOfType<QAApiFor>();
        endpoint.User.Identity.Should().BeOfType<UserIdentityFor>();
        endpoint.QA.Tag.Should().BeOfType<TagFor>().Which.ControllerRoute.Should().Be("/Api/QA/Tag");
        endpoint.QA.Category.Should().BeOfType<CategoryFor>().Which.ControllerRoute.Should().Be("/Api/QA/Category");
        endpoint.Sample.Private.Should().BeOfType<PrivateFor>().Which.ControllerRoute.Should().Be("/Api/Sample/Private");
        endpoint.Diagnostics.WeatherForecast.Should().BeOfType<WeatherForecastFor>().Which.ControllerRoute.Should().Be("/Api/Diagnostics/WeatherForecast");
        endpoint.Sample.Exception.Should().BeOfType<ExceptionControllerFor>().Which.ControllerRoute.Should().Be("/Api/Sample/Exception");
        endpoint.User.Identity.RegisterController.Should().BeOfType<UserIdentityRegisterFor>().Which.ControllerRoute.Should().Be("/Api/User/SampleIdentityRegister");
        endpoint.User.Identity.LoginController.Should().BeOfType<UserIdentityLoginFor>().Which.ControllerRoute.Should().Be("/Api/User/SampleIdentityLogin");
        endpoint.User.Identity.PasswordController.Should().BeOfType<SampleIdentityPasswordFor>().Which.ControllerRoute.Should().Be("/Api/User/SampleIdentityPassword");
        endpoint.User.Identity.ManagementController.Should().BeOfType<SampleIdentityManagementFor>().Which.ControllerRoute.Should().Be("/Api/User/SampleIdentityManagement");
        endpoint.User.Profile.ProfilePicture.Should().BeOfType<ProfilePictureFor>().Which.ControllerRoute.Should().Be("/Api/User/ProfilePicture");
        endpoint.Diagnostics.ClientError.ControllerRoute.Should().Be("/Api/Diagnostics/ClientError");
        endpoint.Diagnostics.NexusStatus.ControllerRoute.Should().Be("/Api/Diagnostics/NexusStatus");
    }
}
