using DRN.Framework.Testing.Contexts.Mailpit;
using DRN.Framework.Testing.Contexts.Postgres;
using DRN.Framework.Testing.Contexts.RabbitMQ;

namespace DRN.Test.Unit.Tests.Framework.Testing.Contexts;

public class ContainerSettingsTests
{
    [Fact]
    public void Mailpit_Should_Pin_The_Default_Image_And_Leave_Test_Ports_Unassigned()
    {
        var settings = new MailpitContainerSettings();
        settings.GetImageTag().Should().Be("axllent/mailpit:v1.34.1@sha256:1c0beb8db617aa61841cfcbb166529a6c246f606059038e3b0bf08d609fbfb3d");
        settings.SmtpHostPort.Should().Be(0);
        settings.WebHostPort.Should().Be(0);

        var custom = new MailpitContainerSettings { Image = "registry.example.com/mailpit", Version = "custom" };
        custom.GetImageTag().Should().Be("registry.example.com/mailpit:custom");
        var pinned = new MailpitContainerSettings { Version = "custom", Digest = MailpitContainerSettings.DefaultDigest };
        pinned.GetImageTag().Should().Be($"axllent/mailpit:custom@{pinned.Digest}");
    }

    [Fact]
    public void Changing_Mailpit_Defaults_Should_Not_Reapply_The_Upstream_Digest()
    {
        var original = MailpitContainerSettings.DefaultVersion;
        try
        {
            MailpitContainerSettings.DefaultVersion = "custom";
            new MailpitContainerSettings().GetImageTag().Should().Be("axllent/mailpit:custom");
        }
        finally
        {
            MailpitContainerSettings.DefaultVersion = original;
        }
    }

    [Fact]
    public void PostgresContainerSettings_GetImageTag_Should_Pin_Default_Image_By_Digest()
    {
        var image = new PostgresContainerSettings().GetImageTag();

        image.Should().Be($"{PostgresContainerSettings.DefaultImage}:{PostgresContainerSettings.DefaultVersion}@{PostgresContainerSettings.DefaultDigest}");
        PostgresContainerSettings.DefaultDigest.Should().StartWith("sha256:");
    }

    [Fact]
    public void RabbitMQContainerSettings_GetImageTag_Should_Pin_Default_Image_By_Digest()
    {
        var image = new RabbitMQContainerSettings().GetImageTag();

        image.Should().Be($"{RabbitMQContainerSettings.DefaultImage}:{RabbitMQContainerSettings.DefaultVersion}@{RabbitMQContainerSettings.DefaultDigest}");
        RabbitMQContainerSettings.DefaultDigest.Should().StartWith("sha256:");
    }

    [Fact]
    public void PostgresContainerSettings_GetImageTag_Should_Not_Reuse_Default_Digest_For_Custom_Tag()
    {
        var settings = new PostgresContainerSettings
        {
            Image = "registry.example.com/postgres",
            Version = "custom"
        };

        settings.GetImageTag().Should().Be("registry.example.com/postgres:custom");
    }

    [Fact]
    public void RabbitMQContainerSettings_GetImageTag_Should_Use_Explicit_Custom_Digest()
    {
        var settings = new RabbitMQContainerSettings
        {
            Image = "registry.example.com/rabbitmq",
            Version = "custom",
            Digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
        };

        settings.GetImageTag().Should().Be(
            "registry.example.com/rabbitmq:custom@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");
    }

    [Fact]
    public void PostgresContainerSettings_GetImageTag_Should_Not_Reuse_Default_Digest_When_DefaultImage_Changes()
    {
        var originalImage = PostgresContainerSettings.DefaultImage;
        try
        {
            PostgresContainerSettings.DefaultImage = "custom-postgres";
            var settings = new PostgresContainerSettings();
            settings.GetImageTag().Should().Be($"custom-postgres:{PostgresContainerSettings.DefaultVersion}");
        }
        finally
        {
            PostgresContainerSettings.DefaultImage = originalImage;
        }
    }

    [Fact]
    public void PostgresContainerSettings_GetImageTag_Should_Not_Reuse_Default_Digest_When_DefaultVersion_Changes()
    {
        var originalVersion = PostgresContainerSettings.DefaultVersion;
        try
        {
            PostgresContainerSettings.DefaultVersion = "17.0";
            var settings = new PostgresContainerSettings();
            settings.GetImageTag().Should().Be($"{PostgresContainerSettings.DefaultImage}:17.0");
        }
        finally
        {
            PostgresContainerSettings.DefaultVersion = originalVersion;
        }
    }

    [Fact]
    public void RabbitMQContainerSettings_GetImageTag_Should_Not_Reuse_Default_Digest_When_DefaultImage_Changes()
    {
        var originalImage = RabbitMQContainerSettings.DefaultImage;
        try
        {
            RabbitMQContainerSettings.DefaultImage = "custom-rabbitmq";
            var settings = new RabbitMQContainerSettings();
            settings.GetImageTag().Should().Be($"custom-rabbitmq:{RabbitMQContainerSettings.DefaultVersion}");
        }
        finally
        {
            RabbitMQContainerSettings.DefaultImage = originalImage;
        }
    }

    [Fact]
    public void RabbitMQContainerSettings_GetImageTag_Should_Not_Reuse_Default_Digest_When_DefaultVersion_Changes()
    {
        var originalVersion = RabbitMQContainerSettings.DefaultVersion;
        try
        {
            RabbitMQContainerSettings.DefaultVersion = "4.2.0";
            var settings = new RabbitMQContainerSettings();
            settings.GetImageTag().Should().Be($"{RabbitMQContainerSettings.DefaultImage}:4.2.0");
        }
        finally
        {
            RabbitMQContainerSettings.DefaultVersion = originalVersion;
        }
    }
}
