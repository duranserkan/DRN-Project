using System.Net.Sockets;
using DRN.Framework.EntityFramework.Context;
using DRN.Framework.EntityFramework.Extensions;
using DRN.Framework.SharedKernel.Enums;
using DRN.Framework.Testing.Contexts.Postgres;
using DRN.Framework.Utils.Data.Encodings;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sample.Infra;
using Sample.Infra.Databases.QA;

namespace DRN.Test.Integration.Tests.Framework.EntityFramework;

public class DrnContextDevelopmentConnectionTests
{
    [Theory]
    [DataInline]
    public async Task AddDbContextWithConventions_Should_Fall_Back_To_A_Writable_Host(DrnTestContext testContext)
    {
        var container = await PostgresContext.StartAsync();
        using var firstHost = new TcpListener(IPAddress.Loopback, 0);
        firstHost.Start();

        var settings = new NpgsqlConnectionStringBuilder(container.GetConnectionString())
        {
            Host = $"{firstHost.LocalEndpoint},{container.Hostname}",
            TargetSessionAttributes = "read-write",
            Pooling = false
        };
        testContext.AddToConfiguration("ConnectionStrings", nameof(QAContext), settings.ConnectionString);
        testContext.ServiceCollection.AddServicesWithAttributes(typeof(DbContextConventions).Assembly);
        testContext.ServiceCollection.AddDbContextWithConventions<QAContext>();

        await using var scope = testContext.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<QAContext>().Database;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        // Require an actual first attempt and close it before PostgreSQL negotiation completes.
        async Task RejectFirstConnectionAsync()
        {
            using var client = await firstHost.AcceptTcpClientAsync(timeout.Token);
            firstHost.Stop();
        }

        await Task.WhenAll(RejectFirstConnectionAsync(), database.OpenConnectionAsync(timeout.Token));

        var connection = (NpgsqlConnection)database.GetDbConnection();
        connection.Host.Should().Be(container.Hostname);
        connection.Port.Should().Be(settings.Port);
        new NpgsqlConnectionStringBuilder(connection.ConnectionString).TargetSessionAttributes.Should().Be("read-write");

        var writable = await database.SqlQueryRaw<bool>(
            "SELECT NOT pg_is_in_recovery() AND current_setting('transaction_read_only') = 'off' AS \"Value\"")
            .SingleAsync(timeout.Token);
        writable.Should().BeTrue();
    }

    [Theory]
    [DataInline(AppEnvironment.Development, "ViveLaRépublique", true)]
    [DataInline(AppEnvironment.Production, "ViveLaRépublique", true)]
    public async Task ConnectionString_Should_Be_Created(DrnTestContext testContext, AppEnvironment environment, string password, bool migrate)
    {
        var host = DbContextConventions.DefaultHost;
        var port = DbContextConventions.DefaultPort;
        if (environment == AppEnvironment.Development)
        {
            var containerSettings = new PostgresContainerSettings { Password = password };
            var container = await testContext.ContainerContext.Postgres.Isolated.StartAsync(containerSettings);
            var csBuilder = new NpgsqlConnectionStringBuilder(container.GetConnectionString());
            host = csBuilder.Host!;
            port = csBuilder.Port;
        }

        var developmentDbSettings = new Dictionary<string, object>
        {
            { nameof(AppSettings.Environment), environment },
            { DbContextConventions.DevPasswordKey, password },
            { DbContextConventions.DevHostKey, host },
            { DbContextConventions.DevPortKey, port },
            { DrnDevelopmentSettings.GetKey(nameof(DrnDevelopmentSettings.AutoMigrateDevelopment)), migrate }
        };

        if (environment != AppEnvironment.Development)
        {
            developmentDbSettings.Add("DrnAppFeatures:SeedKey", "Our true mentor in life is science! - Mustafa Kemal Atatürk (1924)");
            developmentDbSettings.Add("NexusAppSettings:Keys:0:KeyMaterial", new string('A', 32));
            developmentDbSettings.Add("NexusAppSettings:Keys:0:Format", nameof(ByteEncoding.Utf8));
            developmentDbSettings.Add("NexusAppSettings:Keys:0:Default", true);
        }

        testContext.AddToConfiguration(developmentDbSettings);
        testContext.ServiceCollection.AddSampleInfraServices();

        var appSettings = testContext.GetRequiredService<IAppSettings>();
        appSettings.GetValue<string>(DbContextConventions.DevPasswordKey).Should().Be(password);
        appSettings.DevelopmentSettings.AutoMigrateDevelopment.Should().Be(migrate);

        if (environment != AppEnvironment.Development)
        {
            var action = () => DrnContextDevelopmentConnection.GetConnectionString(appSettings, nameof(QAContext));
            action.Should().Throw<ConfigurationException>();

            var serviceProviderValidation = testContext.ValidateServicesAsync;
            //connection strings are not auto-generated other than development environment
            await serviceProviderValidation.Should().ThrowAsync<ConfigurationException>();
            return;
        }

        var connectionString = DrnContextDevelopmentConnection.GetConnectionString(appSettings, nameof(QAContext));
        connectionString.Should().NotBeNull();

        //trigger PostStartupValidation
        await testContext.ValidateServicesAsync();
        var qaContext = testContext.GetRequiredService<QAContext>();
        var migrations = (await qaContext.Database.GetAppliedMigrationsAsync()).ToArray();
        migrations.Length.Should().BePositive();
    }
}
