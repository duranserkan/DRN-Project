using Microsoft.AspNetCore.Identity;
using Sample.Hosted.Settings;

namespace DRN.Test.Unit.Tests.Sample.Settings;

public class IdentityConfigTests
{
    [Fact]
    public void IdentityConfig_Should_Default_To_Confirmed_SignIn_Requirements()
    {
        var config = new IdentityConfig();

        config.RequireConfirmedAccount.Should().BeTrue();
        config.RequireConfirmedEmail.Should().BeTrue();
        config.RequireConfirmedPhoneNumber.Should().BeTrue();
    }

    [Fact]
    public void IdentitySettings_ApplyDefaults_Should_Isolate_Options_Per_Host()
    {
        var firstHostOptions = new IdentityOptions();
        var secondHostOptions = new IdentityOptions();

        IdentitySettings.ApplyDefaults(firstHostOptions);
        IdentitySettings.ApplyDefaults(secondHostOptions);

        firstHostOptions.Lockout.MaxFailedAccessAttempts = 99;
        firstHostOptions.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromHours(2);
        firstHostOptions.Password.RequiredLength = 32;
        firstHostOptions.User.RequireUniqueEmail = false;

        secondHostOptions.Lockout.MaxFailedAccessAttempts.Should().Be(3);
        secondHostOptions.Lockout.DefaultLockoutTimeSpan.Should().Be(TimeSpan.FromMinutes(1));
        secondHostOptions.Password.RequiredLength.Should().Be(IdentitySettings.MinPasswordLength);
        secondHostOptions.User.RequireUniqueEmail.Should().BeTrue();
    }
}
