using System.Net;
using Docker.DotNet;
using DotNet.Testcontainers.Containers;
using DRN.Framework.Testing.Contexts.Mailpit;
using DRN.Framework.Testing.Contexts.Postgres;
using DRN.Framework.Testing.Contexts.RabbitMQ;
using NSubstitute.Extensions;

namespace DRN.Test.Unit.Tests.Framework.Testing.Contexts;

[CollectionDefinition(DisableParallelization = true)]
public sealed class ContainerDefaultsCollection;

[Collection<ContainerDefaultsCollection>]
public class ContainerSettingsTests
{
    private const string PortConflict = "failed to bind host port 0.0.0.0:55141/tcp: address already in use";

    [Fact]
    public void Mailpit_Should_Pin_The_Default_Image_And_Leave_Test_Ports_Unassigned()
    {
        var settings = new MailpitContainerSettings();
        settings.GetImageTag().Should().Be("axllent/mailpit:v1.35.1@sha256:1f1a10999bb1ff72519f4d2693b1e08d878dd90f3beeb6abb5ecf1889f960721");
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

    [Fact]
    public async Task Shared_Postgres_Should_Return_One_Replacement_To_Concurrent_Callers_After_A_Port_Conflict()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failed = Substitute.For<IContainer>();
        failed.StartAsync().Returns(pending.Task);
        var replacement = Substitute.For<IContainer>();
        var started = default(DateTime);
        replacement.StartedTime.Returns(_ => started);
        replacement.StartAsync().Returns(_ =>
        {
            started = DateTime.UnixEpoch;
            return Task.CompletedTask;
        });

        var settings = new PostgresContainerSettings { Database = "shared_qa" };
        var builds = new List<PostgresContainerSettings>();
        var startup = new PostgresSharedContext.SharedStartup<IContainer>("orders", settings, options =>
        {
            builds.Add(options);
            return builds.Count == 1 ? failed : replacement;
        });
        var original = startup.Container;
        var first = startup.StartAsync();
        var waiter = startup.StartAsync();
        settings.ContainerName = "changed";
        pending.SetException(new DockerApiException(HttpStatusCode.InternalServerError, PortConflict));

        var containers = await Task.WhenAll(first, waiter).WaitAsync(TimeSpan.FromSeconds(5));
        containers[0].Should().BeSameAs(replacement);
        containers[1].Should().BeSameAs(replacement);
        startup.Container.Should().NotBeSameAs(original);
        startup.Container.Value.Should().BeSameAs(replacement);
        (await startup.StartAsync()).Should().BeSameAs(replacement);
        builds.Should().HaveCount(2).And.OnlyContain(options => options.Database == "shared_qa" && !options.HasContainerName);
        await failed.Received(1).StartAsync();
        await failed.Received(1).DisposeAsync();
        await replacement.Received(1).StartAsync();
        await replacement.DidNotReceive().DisposeAsync();
    }

    [Theory]
    [DataInlineUnit(0, false, "", PortConflict, true)]
    [DataInlineUnit(5432, false, "", PortConflict, false)]
    [DataInlineUnit(0, true, "", PortConflict, false)]
    [DataInlineUnit(0, false, "named", PortConflict, false)]
    [DataInlineUnit(0, false, "", "failed to bind host port 0.0.0.0:55141/tcp: permission denied", false)]
    [DataInlineUnit(0, false, "", "container socket: address already in use", false)]
    [DataInlineUnit(0, false, "", "failed to set up container networking", false)]
    public async Task Shared_Postgres_Should_Retry_Only_Eligible_Bind_Conflicts_And_Stop_After_One_Retry(
        int port, bool reuse, string name, string response, bool retry)
    {
        var settings = new PostgresContainerSettings { HostPort = port, Reuse = reuse, ContainerName = name };
        var conflict = new DockerApiException(HttpStatusCode.InternalServerError, response);
        var repeated = new DockerApiException(HttpStatusCode.InternalServerError, PortConflict);
        var first = Substitute.For<IContainer>();
        var second = Substitute.For<IContainer>();
        first.StartAsync().Returns(_ => Task.FromException(conflict));
        second.StartAsync().Returns(_ => Task.FromException(repeated));
        var attempts = new Queue<IContainer>([first, second]);
        var startup = new PostgresSharedContext.SharedStartup<IContainer>(PostgresSharedContext.DefaultKey, settings, _ => attempts.Dequeue());

        var start = () => startup.StartAsync();
        var failure = await start.Should().ThrowExactlyAsync<DockerApiException>();

        failure.Which.Should().BeSameAs(retry ? repeated : conflict);
        await first.Received(1).StartAsync();
        await first.Received(retry ? 1 : 0).DisposeAsync();
        await second.Received(retry ? 1 : 0).StartAsync();
        await second.Received(retry ? 1 : 0).DisposeAsync();
        startup.Container.IsValueCreated.Should().Be(!retry);
    }

    [Fact]
    public async Task Shared_Postgres_Should_Preserve_Both_Errors_And_Replace_The_Container_When_Cleanup_Fails()
    {
        var conflict = new DockerApiException(HttpStatusCode.InternalServerError, PortConflict);
        var cleanup = new InvalidOperationException("Cleanup failed");
        var failed = Substitute.For<IContainer>();
        failed.StartAsync().Returns(Task.FromException(conflict));
        failed.ReturnsForAll<ValueTask>(_ => ValueTask.FromException(cleanup));
        var replacement = Substitute.For<IContainer>();
        var attempts = new Queue<IContainer>([failed, replacement]);
        var startup = new PostgresSharedContext.SharedStartup<IContainer>("orders", null, _ => attempts.Dequeue());

        var start = () => startup.StartAsync();
        var failure = await start.Should().ThrowExactlyAsync<AggregateException>();

        failure.Which.InnerExceptions.Should().Equal(conflict, cleanup);
        (await startup.StartAsync().WaitAsync(TimeSpan.FromSeconds(5))).Should().BeSameAs(replacement);
        await replacement.Received(1).StartAsync();
    }

    [Fact]
    public async Task Shared_Postgres_Should_Keep_The_Default_Settings_Selected_At_First_Build_On_Retry()
    {
        var original = PostgresContext.PostgresContainerSettings;
        try
        {
            var failed = Substitute.For<IContainer>();
            failed.StartAsync().Returns(_ => Task.FromException(new DockerApiException(HttpStatusCode.InternalServerError, PortConflict)));
            var replacement = Substitute.For<IContainer>();
            var builds = new List<PostgresContainerSettings>();
            var startup = new PostgresSharedContext.SharedStartup<IContainer>(PostgresSharedContext.DefaultKey, null, options =>
            {
                builds.Add(options);
                return builds.Count == 1 ? failed : replacement;
            });

            PostgresContext.PostgresContainerSettings = new() { Database = "first_build" };
            startup.Container.Value.Should().BeSameAs(failed);
            PostgresContext.PostgresContainerSettings.ContainerName = "changed";
            PostgresContext.PostgresContainerSettings = new() { HostPort = 5432 };

            (await startup.StartAsync()).Should().BeSameAs(replacement);
            builds.Should().HaveCount(2).And.OnlyContain(options => options.Database == "first_build" && !options.HasContainerName);
        }
        finally
        {
            PostgresContext.PostgresContainerSettings = original;
        }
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
