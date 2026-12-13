using System.Diagnostics.CodeAnalysis;
using DotNet.Testcontainers.Containers;
using DRN.Framework.Testing.Contexts.Mailpit;
using DRN.Framework.Testing.Contexts.Postgres;
using DRN.Framework.Testing.Contexts.RabbitMQ;

namespace DRN.Framework.Testing.Contexts;

[SuppressMessage("ReSharper", "MemberCanBePrivate.Global")]
public sealed class ContainerContext(DrnTestContext testContext) : IDisposable
{
    private readonly List<DockerContainer> _isolatedContainers = [];
    private readonly Lock _gate = new();
    private bool _disposed;

    /// <summary>
    /// Intentionally made public to allow extension methods to support more containers
    /// </summary>
    public DrnTestContext TestContext { get; } = testContext;
    public PostgresContext Postgres { get; } = new(testContext);
    public RabbitMQContext RabbitMq { get; } = new(testContext);
    public MailpitContext Mailpit { get; } = new(testContext);

    /// <summary>
    /// Intentionally made public to allow extension methods to support more containers
    /// </summary>
    public void AddContainer(DockerContainer container)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _isolatedContainers.Add(container);
        }
    }

    public Task BindExternalDependenciesAsync() => Postgres.ApplyMigrationsAsync();

    /// <summary>Bind registered database contexts to a shared PostgreSQL container for this test run.</summary>
    public Task BindExternalDependenciesAsync(string postgresKey, PostgresContainerSettings? settings = null) =>
        Postgres.Shared.ApplyMigrationsAsync(postgresKey, settings);

    public void Dispose()
    {
        DockerContainer[] containers;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            containers = [.. _isolatedContainers];
            _isolatedContainers.Clear();
        }
        Task.WaitAll(containers.Select(container => container.DisposeAsync().AsTask()).ToArray());
    }
}
