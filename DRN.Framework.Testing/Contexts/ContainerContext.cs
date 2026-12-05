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
    public void AddContainer(DockerContainer container) => _isolatedContainers.Add(container);

    public async Task BindExternalDependenciesAsync()
    {
        await TestContext.ContainerContext.Postgres.ApplyMigrationsAsync();
    }

    public void Dispose() => Task.WaitAll(_isolatedContainers.Select(c => c.DisposeAsync().AsTask()).ToArray());
}
