using DRN.Framework.Hosting.Identity;
using Microsoft.AspNetCore.Identity;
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

    [Fact]
    public void DrnIdentityDefaults_Should_Isolate_Options_Per_Host()
    {
        var firstHostOptions = new IdentityOptions();
        var secondHostOptions = new IdentityOptions();

        DrnIdentityDefaults.ApplyDefaults(firstHostOptions);
        DrnIdentityDefaults.ApplyDefaults(secondHostOptions);

        firstHostOptions.Lockout.MaxFailedAccessAttempts = 99;
        firstHostOptions.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromHours(2);
        firstHostOptions.Password.RequiredLength = 32;
        firstHostOptions.User.RequireUniqueEmail = false;

        secondHostOptions.Lockout.MaxFailedAccessAttempts.Should().Be(5);
        secondHostOptions.Lockout.DefaultLockoutTimeSpan.Should().Be(TimeSpan.FromMinutes(5));
        secondHostOptions.Password.RequiredLength.Should().Be(DrnIdentityDefaults.MinPasswordLength);
        secondHostOptions.User.RequireUniqueEmail.Should().BeTrue();
    }
}
