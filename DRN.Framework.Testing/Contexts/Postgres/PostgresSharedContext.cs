using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace DRN.Framework.Testing.Contexts.Postgres;

/// <summary>
/// Shares a PostgreSQL container per nonblank, case-sensitive key for the lifetime of the test process.
/// The first caller selects the settings. Testcontainers owns cleanup after the run.
/// </summary>
public sealed class PostgresSharedContext(DrnTestContext testContext)
{
    public const string DefaultKey = "default";

    // Only container state survives the test. Never cache a test context or its service provider here.
    private static readonly ConcurrentDictionary<string, SharedContainer> Containers = new(StringComparer.Ordinal);

    // Different keys still replace the same test's configuration and temporary provider.
    private readonly SemaphoreSlim _bindingLock = new(1, 1);

    internal static SharedContainer GetOrAdd(string key, PostgresContainerSettings? settings = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key != DefaultKey && settings?.Reuse == true)
            throw new ArgumentException("Set Reuse to false to keep named PostgreSQL containers separate across keys and test runs.", nameof(settings));

        return Containers.GetOrAdd(key, static (name, options) => new SharedContainer(name, options?.Clone()), settings);
    }

    /// <summary>Starts or retrieves the container without changing the test configuration.</summary>
    public Task<PostgreSqlContainer> StartAsync(string key, PostgresContainerSettings? settings = null) =>
        GetContainerAsync(key, settings, bind: false);

    /// <summary>Binds this test to the container and migrates each registered context type once per key.</summary>
    public Task<PostgreSqlContainer> ApplyMigrationsAsync(string key, PostgresContainerSettings? settings = null) =>
        GetContainerAsync(key, settings, bind: true);

    /// <summary>Creates a single context's schema without migrations. Use a dedicated key for this database.</summary>
    public Task<PostgreSqlContainer> EnsureDatabaseAsync<TContext>(string key, PostgresContainerSettings? settings = null)
        where TContext : DbContext =>
        GetContainerAsync(key, settings, bind: true, ensureCreatedType: typeof(TContext));

    private async Task<PostgreSqlContainer> GetContainerAsync(string key, PostgresContainerSettings? settings, bool bind, Type? ensureCreatedType = null)
    {
        var shared = GetOrAdd(key, settings);
        var container = await shared.StartAsync();
        if (!bind) return container;

        await _bindingLock.WaitAsync();
        try
        {
            await PrepareDatabaseAsync(shared, container, ensureCreatedType);
            return container;
        }
        finally
        {
            _bindingLock.Release();
        }
    }

    private async Task PrepareDatabaseAsync(SharedContainer shared, PostgreSqlContainer container, Type? ensureCreatedType)
    {
        Exception? setupException = null;
        try
        {
            var dbContexts = PostgresContext.SetConnectionStrings(testContext, container);
            await shared.InitializeSchemaAsync(dbContexts, ensureCreatedType);
        }
        catch (Exception ex)
        {
            setupException = ex;
        }

        try
        {
            // Schema setup uses a temporary provider, separate from any active application host.
            await testContext.DisposeOwnedServiceProviderAsync();
        }
        catch (Exception ex) when (setupException != null)
        {
            throw new AggregateException(setupException, ex);
        }

        if (setupException != null)
            ExceptionDispatchInfo.Capture(setupException).Throw();
    }

    internal sealed class SharedContainer(string key, PostgresContainerSettings? settings)
    {
        private readonly SemaphoreSlim _startLock = new(1, 1);
        private readonly SemaphoreSlim _migrationLock = new(1, 1);
        private readonly HashSet<Type> _migratedTypes = [];

        internal Lazy<PostgreSqlContainer> Container { get; } = new(() =>
            PostgresContext.BuildContainer(settings ?? (key == DefaultKey ? PostgresContext.PostgresContainerSettings : null)));

        internal async Task<PostgreSqlContainer> StartAsync()
        {
            await _startLock.WaitAsync();
            try
            {
                var container = Container.Value;
                if (container.StartedTime == default)
                    await container.StartAsync();

                return container;
            }
            finally
            {
                _startLock.Release();
            }
        }

        internal async Task InitializeSchemaAsync(DbContext[] dbContexts, Type? ensureCreatedType)
        {
            await _migrationLock.WaitAsync();
            try
            {
                if (ensureCreatedType != null)
                    await PostgresContext.EnsureDatabaseAsync(dbContexts, ensureCreatedType);
                else
                    await ApplyMigrationsAsync(dbContexts);
            }
            finally
            {
                _migrationLock.Release();
            }
        }

        private async Task ApplyMigrationsAsync(DbContext[] dbContexts)
        {
            foreach (var dbContext in dbContexts)
            {
                var type = dbContext.GetType();
                if (_migratedTypes.Contains(type)) continue;

                await dbContext.Database.MigrateAsync();
                _migratedTypes.Add(type);
            }
        }
    }
}
