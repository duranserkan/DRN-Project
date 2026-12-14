using DRN.Framework.Hosting.Extensions;
using Microsoft.Net.Http.Headers;

namespace DRN.Test.Unit.Tests.Framework.Hosting;

public class AppSettingsExtensionsTests
{
    [Theory]
    [DataInlineUnit("Preferences")]
    [DataInlineUnit("A0!#$%&'*+-.^_`|~z")]
    public void GetCookieName_Should_Preserve_Valid_App_Specific_Names(string purpose)
    {
        using var settings = SettingsProvider.Development(new { ApplicationName = "Sample" });

        settings.GetCookieName(purpose).Should().Be(settings.GetAppSpecificName(purpose));
    }

    [Fact]
    public void GetCookieName_Should_Reject_Null_Arguments()
    {
        var settings = Substitute.For<IAppSettings>();
        var missingSettings = () => AppSettingsExtensions.GetCookieName(null!, "Preferences");
        var missingPurpose = () => settings.GetCookieName(null!);

        missingSettings.Should().Throw<ArgumentNullException>().WithParameterName("settings");
        missingPurpose.Should().Throw<ArgumentNullException>().WithParameterName("purpose");
    }

    [Theory]
    [DataInlineUnit("")]
    [DataInlineUnit(" ")]
    [DataInlineUnit("User Preferences")]
    [DataInlineUnit("User=Preferences")]
    [DataInlineUnit("Prefs;Path")]
    [DataInlineUnit("Prefs\r\n")]
    [DataInlineUnit("Préférences")]
    public void GetCookieName_Should_Reject_Invalid_Purposes_Before_Naming(string purpose)
    {
        var settings = Substitute.For<IAppSettings>();
        var getName = () => settings.GetCookieName(purpose);

        getName.Should().ThrowExactly<ArgumentException>().WithParameterName(nameof(purpose));
        settings.DidNotReceive().GetAppSpecificName(Arg.Any<string>());
    }

    [Theory]
    [DataInlineUnit("Café.Preferences")]
    [DataInlineUnit("App/Preferences")]
    [DataInlineUnit("App Preferences")]
    public void GetCookieName_Should_Return_A_Stable_Writable_Name_For_Invalid_Generated_Tokens(string generated)
    {
        var settings = Substitute.For<IAppSettings>();
        settings.GetAppSpecificName("Preferences").Returns(generated);

        var name = settings.GetCookieName("Preferences");
        var http = new DefaultHttpContext();
        http.Response.Cookies.Append(name, "value", new CookieOptions { Secure = true });

        SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.Single()!).Name.Value.Should().Be(name);
        name.Should().Be(settings.GetCookieName("Preferences"));
    }

    [Fact]
    public void GetCookieName_Should_Reject_A_Blank_Generated_Name()
    {
        var settings = Substitute.For<IAppSettings>();
        settings.GetAppSpecificName("Preferences").Returns(" ");
        var getName = () => settings.GetCookieName("Preferences");

        getName.Should().Throw<ConfigurationException>();
    }
}
