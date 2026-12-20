using DRN.Framework.Testing.Contexts.Postgres;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sample.Infra.Databases.DrnDataProtection;
using Sample.Infra.Databases.QA;
using Sample.Infra.Databases.QB;
using Sample.Infra.Databases.SampleIdentity;

namespace DRN.Test.Integration.Helpers;

internal sealed class PrivatePostgresDatabase(string? host, int port, string database)
{
    // Share the server only. The shared migration cache is keyed by context type, not by database.
    internal static async Task<PrivatePostgresDatabase> BindAsync(DrnTestContext context)
    {
        var server = await context.ContainerContext.Postgres.Shared.StartAsync("private-databases");
        var name = $"drn_case_{Guid.NewGuid():N}";
        var target = new NpgsqlConnectionStringBuilder(server.GetConnectionString()) { Database = name, Pooling = false };
        var contexts = PostgresContext.GetDbContextCollection(context.ServiceCollection);
        foreach (var key in contexts.ServiceDescriptors.Keys)
            contexts.ConnectionStrings.Upsert(key, target.ConnectionString);

        context.AddToConfiguration(contexts.ConnectionStrings);
        return new PrivatePostgresDatabase(target.Host, target.Port, name);
    }

    internal static async Task<PrivatePostgresDatabase> MigrateSampleAsync(DrnTestContext context)
    {
        var token = TestContext.Current.CancellationToken;
        await context.PostgresBindingLock.WaitAsync(token);
        try
        {
            PrivatePostgresDatabase target;
            try
            {
                target = await BindAsync(context);
                var contexts = PostgresContext.GetDbContextCollection(context.ServiceCollection);
                var databases = contexts.GetDbContexts(context.BuildServiceProvider());
                target.VerifySample(databases);
                foreach (var db in databases)
                    await db.Database.MigrateAsync(token);
            }
            catch (Exception setupFailure)
            {
                try
                {
                    await context.DisposeOwnedServiceProviderAsync();
                }
                catch (Exception disposalFailure)
                {
                    throw new AggregateException(setupFailure, disposalFailure);
                }

                throw;
            }

            await context.DisposeOwnedServiceProviderAsync();
            return target;
        }
        finally
        {
            context.PostgresBindingLock.Release();
        }
    }

    internal void VerifySample(DbContext[] databases)
    {
        databases.OfType<SampleIdentityContext>().Should().ContainSingle();
        databases.OfType<DrnDataProtectionContext>().Should().ContainSingle();
        databases.OfType<QAContext>().Should().ContainSingle();
        databases.OfType<QBContext>().Should().ContainSingle();
        foreach (var db in databases)
            Verify(db);
    }

    internal void Verify(DbContext db)
    {
        var actual = new NpgsqlConnectionStringBuilder(db.Database.GetDbConnection().ConnectionString);
        if (actual.Host != host || actual.Port != port || actual.Database != database || actual.Pooling)
            throw new InvalidOperationException($"Unexpected PostgreSQL target for {db.GetType().Name}.");
    }
}
