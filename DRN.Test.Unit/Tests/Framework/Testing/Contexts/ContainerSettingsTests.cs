using DRN.Framework.Testing.Contexts.Mailpit;
using DRN.Framework.Testing.Contexts.Postgres;
using DRN.Framework.Testing.Contexts.RabbitMQ;

namespace DRN.Test.Unit.Tests.Framework.Testing.Contexts;

[CollectionDefinition(DisableParallelization = true)]
public sealed class ContainerDefaultsCollection;

[Collection<ContainerDefaultsCollection>]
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
    public void Blank_Image_And_Version_Should_Use_The_Pinned_Default()
    {
        var settings = new MailpitContainerSettings { Image = " ", Version = " ", Digest = " " };
        settings.GetImageTag().Should().Be(new MailpitContainerSettings().GetImageTag());
    }

    [Fact]
    public void Whitespace_Padded_Defaults_Should_Be_Trimmed_Consistently()
    {
        var originalImage = MailpitContainerSettings.DefaultImage;
        var originalVersion = MailpitContainerSettings.DefaultVersion;
        var originalDigest = MailpitContainerSettings.DefaultDigest;
        const string customDigest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        try
        {
            MailpitContainerSettings.DefaultImage = " registry.example.com/mailpit ";
            MailpitContainerSettings.DefaultVersion = " custom ";
            MailpitContainerSettings.DefaultDigest = $" {customDigest} ";
            new MailpitContainerSettings().GetImageTag().Should().Be($"registry.example.com/mailpit:custom@{customDigest}");
        }
        finally
        {
            MailpitContainerSettings.DefaultImage = originalImage;
            MailpitContainerSettings.DefaultVersion = originalVersion;
            MailpitContainerSettings.DefaultDigest = originalDigest;
        }
    }

    [Theory]
    [DataInlineUnit("sha256:1234")]
    [DataInlineUnit("sha256:")]
    [DataInlineUnit("sha256:0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF")]
    [DataInlineUnit("sha512:1")]
    [DataInlineUnit("SHA512:abc")]
    [DataInlineUnit("example..hash:abc")]
    [DataInlineUnit("example-:abc")]
    [DataInlineUnit("example:ab+c")]
    [DataInlineUnit("missing-separator")]
    [DataInlineUnit("registry/image:tag@sha256:1234")]
    public void Invalid_Digest_Should_Be_Rejected(string digest)
    {
        var settings = new MailpitContainerSettings { Digest = digest };
        var resolve = () => settings.GetImageTag();
        resolve.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Valid_Sha512_And_Extensible_Oci_Digests_Should_Be_Preserved()
    {
        var sha512 = "sha512:" + new string('a', 128);
        const string custom = "example+v1.hash_2-3:AbC_0-9=";
        var tag = $"{MailpitContainerSettings.DefaultImage}:{MailpitContainerSettings.DefaultVersion}";
        new MailpitContainerSettings { Digest = sha512 }.GetImageTag().Should().Be($"{tag}@{sha512}");
        new MailpitContainerSettings { Digest = custom }.GetImageTag().Should().Be($"{tag}@{custom}");
    }

    [Theory]
    [DataInlineUnit(0, false, "", true)]
    [DataInlineUnit(5432, false, "", false)]
    [DataInlineUnit(0, true, "", false)]
    [DataInlineUnit(0, false, "named", false)]
    public void Postgres_Should_Only_Retry_Port_Conflicts_For_Unnamed_Disposable_Containers_With_Assigned_Ports(
        int port, bool reuse, string name, bool retry)
    {
        var settings = new PostgresContainerSettings { HostPort = port, Reuse = reuse, ContainerName = name };
        const string conflict = "failed to bind host port 0.0.0.0:55141/tcp: address already in use";

        PostgresContextIsolated.CanRetryPortBinding(settings, conflict).Should().Be(retry);
    }

    [Theory]
    [DataInlineUnit("failed to bind host port 0.0.0.0:55141/tcp: permission denied")]
    [DataInlineUnit("container socket: address already in use")]
    [DataInlineUnit("failed to set up container networking")]
    public void Postgres_Should_Propagate_Other_Network_Failures(string response)
    {
        PostgresContextIsolated.CanRetryPortBinding(new PostgresContainerSettings(), response).Should().BeFalse();
    }

    [Fact]
    public void Shared_Postgres_Should_Resolve_One_Lazy_Container_Per_Case_Sensitive_Key()
    {
        var defaultContainer = PostgresSharedContext.GetOrAdd(PostgresSharedContext.DefaultKey).Container;
        var named = PostgresSharedContext.GetOrAdd("orders").Container;

        defaultContainer.Should().BeSameAs(PostgresContext.Container);
        named.Should().NotBeSameAs(defaultContainer);
        named.Should().BeSameAs(PostgresSharedContext.GetOrAdd("orders").Container);
        named.Should().NotBeSameAs(PostgresSharedContext.GetOrAdd("Orders").Container);
        named.IsValueCreated.Should().BeFalse();
    }

    [Fact]
    public void Shared_Postgres_Should_Replace_A_Failed_Build_And_Keep_The_Replacement()
    {
        const string key = "invalid-postgres-digest";
        var failed = PostgresSharedContext.GetOrAdd(key, new PostgresContainerSettings { Digest = "sha256:1234" });
        var build = () => failed.Container.Value;

        build.Should().Throw<ArgumentException>().WithMessage("*image checksum*");
        var replacement = PostgresSharedContext.GetOrAdd(key, new PostgresContainerSettings());
        replacement.Should().NotBeSameAs(failed);

        build.Should().Throw<ArgumentException>();
        PostgresSharedContext.GetOrAdd(key).Should().BeSameAs(replacement);
        replacement.Container.IsValueCreated.Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("")]
    [DataInlineUnit(" \t")]
    public void Shared_Postgres_Should_Reject_Blank_Keys(string? key)
    {
        var resolve = () => PostgresSharedContext.GetOrAdd(key!);

        resolve.Should().Throw<ArgumentException>().WithParameterName(nameof(key));
    }

    [Fact]
    public void Named_Postgres_Should_Reject_Docker_Reuse_Across_Test_Runs()
    {
        var settings = new PostgresContainerSettings { Reuse = true };
        var resolve = () => PostgresSharedContext.GetOrAdd("reusable", settings);

        resolve.Should().Throw<ArgumentException>().WithParameterName("settings");
    }

    [Fact]
    public void PostgresContainerSettings_GetImageTag_Should_Pin_Default_Image_By_Digest()
    {
        var image = new PostgresContainerSettings().GetImageTag();

        image.Should().Be($"{PostgresContainerSettings.DefaultImage}:{PostgresContainerSettings.DefaultVersion}@{PostgresContainerSettings.DefaultDigest}");
        PostgresContainerSettings.DefaultDigest.Should().StartWith("sha256:");
    }

    [Fact]
    public void Postgres_Clone_Should_Keep_The_Original_Image_Pin_When_Process_Defaults_Change()
    {
        var originalVersion = PostgresContainerSettings.DefaultVersion;
        var settings = new PostgresContainerSettings { HostPort = 5432 };
        var pinned = $"{PostgresContainerSettings.DefaultImage}:{originalVersion}@{PostgresContainerSettings.DefaultDigest}";
        try
        {
            PostgresContainerSettings.DefaultVersion = "custom";
            var clone = settings.Clone(5433);
            clone.GetImageTag().Should().Be(pinned);
            clone.HostPort.Should().Be(5433);
            settings.HostPort.Should().Be(5432);
        }
        finally
        {
            PostgresContainerSettings.DefaultVersion = originalVersion;
        }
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
