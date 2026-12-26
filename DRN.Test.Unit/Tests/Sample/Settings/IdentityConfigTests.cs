using Sample.Hosted.Settings;

namespace DRN.Test.Unit.Tests.Sample.Settings;

public class IdentityConfigTests
{
    [Fact]
    public void Development_Settings_Should_Not_Choose_An_Administrator_Without_The_Mailpit_Launcher()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Sample.Hosted", "appsettings.json")))
            directory = directory.Parent;
        if (directory == null) throw new DirectoryNotFoundException("Sample.Hosted configuration not found.");

        using var configuration = new ConfigurationManager();
        configuration.SetBasePath(Path.Combine(directory.FullName, "Sample.Hosted"))
            .AddJsonFile("appsettings.json")
            .AddJsonFile("appsettings.Development.json");

        configuration["Identity:InitialSystemAdminEmail"].Should().BeNullOrWhiteSpace();
    }

    [Theory]
    [DataInlineUnit("  Operator@example.test  ", "Operator@example.test")]
    [DataInlineUnit("    ", null)]
    public void Bootstrap_Address_Should_Trim_Once_And_Allow_Blank(string configured, string? expected)
    {
        var config = new IdentityConfig { InitialSystemAdminEmail = configured };
        config.InitialSystemAdminEmail.Should().Be(expected);
    }

    [Theory]
    [DataInlineUnit("invalid")]
    [DataInlineUnit("bad!name@example.com")]
    [DataInlineUnit("operator@example.test\nother@example.test")]
    [DataInlineUnit("Jane <operator@example.test>")]
    public void Bootstrap_Configuration_Should_Reject_An_Unusable_Address(string configured)
    {
        var bind = () => new IdentityConfig { InitialSystemAdminEmail = configured };
        bind.Should().Throw<ConfigurationException>().WithMessage("*Identity:InitialSystemAdminEmail*");
    }

    [Fact]
    public void IdentityConfig_Should_Require_Confirmed_Accounts_And_Make_Phone_Confirmation_Optional_By_Default()
    {
        var config = new IdentityConfig();

        config.RequireConfirmedAccount.Should().BeTrue();
        config.RequireConfirmedPhoneNumber.Should().BeFalse();
    }
}
