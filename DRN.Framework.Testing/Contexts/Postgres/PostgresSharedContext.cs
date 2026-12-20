using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Docker.DotNet;
using DotNet.Testcontainers.Containers;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace DRN.Framework.Testing.Contexts.Postgres;

/// <summary>
/// Shares a PostgreSQL container per nonblank, case-sensitive key for the lifetime of the test process.
/// The first successful build selects the settings. Testcontainers owns cleanup after the run.
/// </summary>
public sealed class PostgresSharedContext(DrnTestContext testContext)
{
    public const string DefaultKey = "default";

    // Only container state survives the test. Never cache a test context or its service provider here.
    private static readonly ConcurrentDictionary<string, SharedContainer> Containers = new(StringComparer.Ordinal);

    internal static SharedContainer GetOrAdd(string key, PostgresContainerSettings? settings = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (key != DefaultKey && settings?.Reuse == true)
            throw new ArgumentException("Set Reuse to false to keep named PostgreSQL containers separate across keys and test runs.", nameof(settings));

        return Containers.GetOrAdd(key, static (name, options) => new SharedContainer(name, options), settings);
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

        await testContext.PostgresBindingLock.WaitAsync();
        try
        {
            await PrepareDatabaseAsync(shared, container, ensureCreatedType);
            return container;
        }
        finally
        {
            testContext.PostgresBindingLock.Release();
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

    internal sealed class SharedStartup<TContainer> where TContainer : IContainer
    {
        private readonly SemaphoreSlim _startLock = new(1, 1);
        private readonly string _key;
        private readonly Func<PostgresContainerSettings, TContainer> _build;
        private PostgresContainerSettings? _settings;
        private volatile Lazy<TContainer> _container;

        internal SharedStartup(string key, PostgresContainerSettings? settings, Func<PostgresContainerSettings, TContainer> build)
        {
            _key = key;
            _settings = settings?.Clone();
            _build = build;
            _container = new(BuildContainer);
        }

        // Resolve process defaults at first use and keep that snapshot for replacement containers.
        private PostgresContainerSettings Settings => _settings ??= _key == DefaultKey
            ? PostgresContext.PostgresContainerSettings.Clone()
            : new PostgresContainerSettings();

        private TContainer BuildContainer() => _build(Settings);
        internal Lazy<TContainer> Container => _container;

        internal async Task<TContainer> StartAsync()
        {
            await _startLock.WaitAsync();
            try
            {
                var retried = false;
                while (true)
                {
                    var container = _container.Value;
                    if (container.StartedTime != default) return container;

                    try
                    {
                        await container.StartAsync();
                        return container;
                    }
                    catch (DockerApiException ex) when (PostgresContext.CanRetryPortBinding(Settings, ex.ResponseBody))
                    {
                        await DiscardFailedContainerAsync(container, ex);
                        if (retried) throw;
                        retried = true;
                    }
                }
            }
            finally
            {
                _startLock.Release();
            }
        }

        private async Task DiscardFailedContainerAsync(TContainer container, DockerApiException conflict)
        {
            // Leave a fresh lazy for the next caller even if the retry or cleanup fails.
            _container = new(BuildContainer);
            try
            {
                await container.DisposeAsync();
            }
            catch (Exception cleanup)
            {
                throw new AggregateException(conflict, cleanup);
            }
        }
    }

    internal sealed class SharedContainer
    {
        private readonly SharedStartup<PostgreSqlContainer> _startup;
        private readonly SemaphoreSlim _migrationLock = new(1, 1);
        private readonly HashSet<Type> _migratedTypes = [];

        internal SharedContainer(string key, PostgresContainerSettings? settings)
        {
            _startup = new(key, settings, options =>
            {
                try
                {
                    return PostgresContext.BuildContainer(options);
                }
                catch
                {
                    // Lazy caches construction failures. Leave any replacement for the same key intact.
                    Containers.TryRemove(new(key, this));
                    throw;
                }
            });
        }

        internal Lazy<PostgreSqlContainer> Container => _startup.Container;
        internal Task<PostgreSqlContainer> StartAsync() => _startup.StartAsync();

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
