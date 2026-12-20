using Docker.DotNet;
using DRN.Framework.Testing.Contexts.Postgres;
using DRN.Framework.Testing.Contexts.RabbitMQ;
using Microsoft.EntityFrameworkCore;
using Sample.Infra;
using Sample.Infra.Databases.QA;
using Testcontainers.PostgreSql;

namespace DRN.Test.Integration.Tests.Framework.Testing;

public class ContainerContextPostgresTests
{
    [Theory]
    [DataInline]
    public async Task ContainerContext_Should_Migrate_DbContexts(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        var postgres = context.ContainerContext.Postgres;
        var container = await postgres.ApplyMigrationsAsync();
        container.Should().BeSameAs(await postgres.Shared.StartAsync(PostgresSharedContext.DefaultKey));
        container.Should().BeSameAs(await PostgresContext.StartAsync());
        container.Should().BeSameAs(PostgresContext.Container.Value);

        var qaContext = context.GetRequiredService<QAContext>();
        var appliedMigrations = await qaContext.Database.GetAppliedMigrationsAsync();

        appliedMigrations.Any().Should().BeTrue();
    }

    [Theory]
    [DataInline]
    public async Task Shared_Postgres_Should_Migrate_Once_Per_Key_And_Outlive_The_First_Test_Context(DrnTestContext context)
    {
        const string key = "container-context-migrations";
        var settings = new PostgresContainerSettings { Database = "shared_qa" };
        context.ServiceCollection.AddSampleInfraServices();
        var defaultContainer = await context.ContainerContext.Postgres.ApplyMigrationsAsync();

        var invalid = new PostgresContainerSettings { Digest = "sha256:1234" };
        Func<Task> start = () => context.ContainerContext.Postgres.Shared.StartAsync(key, invalid);
        await start.Should().ThrowAsync<ArgumentException>().WithMessage("*image checksum*");

        // Fail after Docker creates the first container, before it starts or runs migrations.
        var entry = PostgresSharedContext.GetOrAdd(key, settings);
        var failed = entry.Container.Value;
        failed.Created += (_, _) => throw new DockerApiException(HttpStatusCode.InternalServerError,
            "failed to bind host port 0.0.0.0:55141/tcp: address already in use");

        var seedCalls = 0;
        void TrackMigrations(DrnTestContext testContext) =>
            testContext.ServiceCollection.ConfigureDbContext<QAContext>(options => options.UseAsyncSeeding((_, _, _) =>
            {
                Interlocked.Increment(ref seedCalls);
                return Task.CompletedTask;
            }));

        PostgreSqlContainer shared;
        using (var first = new DrnTestContext(context.MethodContext.TestMethod))
        {
            first.ServiceCollection.AddSampleInfraServices();
            TrackMigrations(first);
            TrackMigrations(context);

            var containers = await Task.WhenAll(
                first.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(key, settings),
                context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(key, settings));

            shared = containers[0];
            shared.Should().BeSameAs(containers[1]);
            shared.Should().NotBeSameAs(failed);
            PostgresSharedContext.GetOrAdd(key).Should().BeSameAs(entry);
            entry.Container.Value.Should().BeSameAs(shared);
            shared.Should().NotBeSameAs(defaultContainer);
            first.HasOwnedServiceProvider.Should().BeFalse();
            context.HasOwnedServiceProvider.Should().BeFalse();
        }

        await context.ContainerContext.BindExternalDependenciesAsync();
        await context.ContainerContext.BindExternalDependenciesAsync(key, new PostgresContainerSettings { Database = "other_qa" });
        var retrieved = await context.ContainerContext.Postgres.Shared.StartAsync(key);
        retrieved.Should().BeSameAs(shared);
        seedCalls.Should().Be(1);

        var qaContext = context.GetRequiredService<QAContext>();
        qaContext.Database.GetDbConnection().Database.Should().Be(settings.Database);
        (await qaContext.Database.GetAppliedMigrationsAsync()).Should().NotBeEmpty();
    }

    [Theory]
    [DataInline]
    public async Task Shared_Postgres_Should_Serialize_Bindings_Across_Wrappers_Of_One_Test_Context(DrnTestContext context)
    {
        const string key = "container-context-binding";
        var postgres = context.ContainerContext.Postgres;
        var other = new PostgresSharedContext(context);
        context.ServiceCollection.AddSampleInfraServices();
        var defaultContainer = await postgres.ApplyMigrationsAsync();
        var namedContainer = await postgres.Shared.StartAsync(key);

        var timeout = TimeSpan.FromSeconds(30);
        var seeding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        context.ServiceCollection.ConfigureDbContext<QAContext>(options => options.UseAsyncSeeding(async (db, _, token) =>
        {
            seeding.SetResult();
            await resume.Task.WaitAsync(timeout, token);
            context.GetRequiredService<QAContext>().Should().BeSameAs(db);
        }));

        var cancellationToken = TestContext.Current.CancellationToken;
        var first = postgres.Shared.ApplyMigrationsAsync(key);
        Task pendingBindings = first;
        PostgreSqlContainer[] containers;
        bool completedDuringSeeding;
        try
        {
            // Surface a migration failure before the seed callback instead of waiting for a timeout.
            var ready = await Task.WhenAny(seeding.Task, first).WaitAsync(timeout, cancellationToken);
            await ready;
            seeding.Task.IsCompletedSuccessfully.Should().BeTrue();
            var second = other.ApplyMigrationsAsync(PostgresSharedContext.DefaultKey);
            completedDuringSeeding = second.IsCompleted;
            var bindings = Task.WhenAll(first, second);
            pendingBindings = bindings;
            resume.SetResult();
            containers = await bindings.WaitAsync(timeout, cancellationToken);
        }
        catch (Exception testFailure)
        {
            // WaitAsync can end before the bindings. Let them finish before xUnit disposes the context.
            resume.TrySetResult();
            try
            {
                await pendingBindings;
            }
            catch (Exception bindingFailure) when (!ReferenceEquals(bindingFailure, testFailure))
            {
                throw new AggregateException(testFailure, bindingFailure);
            }

            throw;
        }

        completedDuringSeeding.Should().BeFalse();
        containers[0].Should().BeSameAs(namedContainer);
        containers[1].Should().BeSameAs(defaultContainer);
        context.HasOwnedServiceProvider.Should().BeFalse();
    }

    [Theory]
    [DataInline]
    public async Task Shared_Postgres_Should_Create_A_Dedicated_Schema_Without_Migrations(DrnTestContext context)
    {
        const string key = "container-context-prototype";
        context.ServiceCollection.AddSampleInfraServices();
        var shared = context.ContainerContext.Postgres.Shared;
        var container = await shared.StartAsync(key);

        var prototype = await shared.EnsureDatabaseAsync<QAContext>(key);

        prototype.Should().BeSameAs(container);
        context.HasOwnedServiceProvider.Should().BeFalse();
        var qaContext = context.GetRequiredService<QAContext>();
        (await qaContext.Database.GetAppliedMigrationsAsync()).Should().BeEmpty();
        (await qaContext.Categories.AnyAsync()).Should().BeFalse();
    }
}

public class ContainerContextRabbitMqTests
{
    [TheoryDebuggerOnly]
    [DataInline]
    public async Task ContainerContext_Should_Create_RabbitMq_Container(DrnTestContext _)
    {
        var container = await RabbitMQContext.StartAsync();
        var connectionString = container.GetConnectionString();
        connectionString.Should().NotBeNull();
    }
}
