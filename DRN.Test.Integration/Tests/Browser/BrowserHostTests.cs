using System.Security.Cryptography;
using System.Text;
using DRN.Framework.Testing.Contexts.Postgres;
using DRN.Test.Integration.Helpers;
using Npgsql;
using Testcontainers.PostgreSql;

namespace DRN.Test.Integration.Tests.Browser;

public class BrowserHostTests
{
    // The private runner owns the socket and the deadline. Ordinary MTP and coverage jobs must never start it.
    [Theory(Explicit = true)]
    [IsolatedHostingData]
    public async Task Run_Playwright_Host(DrnTestContext context)
    {
        using var environment = TestEnvironment.SetTestContextEnabledScope(true);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        // Allow startup, privacy probes and the full browser budget, plus orderly disposal.
        deadline.CancelAfter(TimeSpan.FromMinutes(20));
        var token = deadline.Token;
        var directory = BrowserControl.PrivateDirectory();
        var stage = "private PostgreSQL";
        try
        {
            await using var database = CreateDatabaseServer();
            await database.StartAsync(token);
            var connection = new NpgsqlConnectionStringBuilder(database.GetConnectionString());
            if (connection.Host is not ("localhost" or "127.0.0.1") || connection.Port <= 0)
                throw new InvalidOperationException();
            connection.Host = "127.0.0.1";

            // Each suite has an independent quota, clock, database and inbox. The parent owns only the server.
            using var shell = NewContext();
            using var identity = NewContext();
            using var profile = NewContext();
            using var admin = NewContext();
            var suites = new Dictionary<string, BrowserAccounts>(StringComparer.Ordinal);
            HashSet<RazorSelector>? development = null;
            await StartSuiteAsync(shell, "shell");
            await StartSuiteAsync(identity, "identity");
            await StartSuiteAsync(profile, "profile");
            await StartSuiteAsync(admin, "admin");

            stage = "browser control";
            await BrowserControl.RunAsync(directory, suites, token);
            stage = "host teardown";
            return;

            DrnTestContext NewContext() => new(context.MethodContext.TestMethod, triggerStartUp: false);

            async Task StartSuiteAsync(DrnTestContext suiteContext, string suite)
            {
                stage = $"{suite} startup";
                var accounts = await BrowserAccounts.StartAsync(suiteContext, connection.ConnectionString, suite, token);
                suites.Add(suite, accounts);
                var selectors = RazorPageInventory.Discover(accounts.Services);
                development ??= selectors.ToHashSet();
                if (selectors.Length == 0 || development.Count != selectors.Length || !development.SetEquals(selectors))
                    throw new InvalidOperationException("Development hosts disagree on the available Razor Pages.");
            }
        }
        catch (Exception)
        {
            // Framework and container errors can contain connection details, tokens or account data.
            await using var failure = File.Open(Path.Combine(directory, "failure"), FileMode.CreateNew, FileAccess.Write);
            await failure.WriteAsync(Encoding.UTF8.GetBytes(stage), TestContext.Current.CancellationToken);
            throw new InvalidOperationException($"Hosted Playwright failed during {stage}.");
        }
    }

    private static PostgreSqlContainer CreateDatabaseServer()
    {
        var image = new PostgresContainerSettings().GetImageTag();
        if (!image.Contains("@sha256:", StringComparison.Ordinal))
            throw new InvalidOperationException("PostgreSQL must be pinned.");

        return new PostgreSqlBuilder(image)
            .WithPassword(RandomNumberGenerator.GetHexString(64))
            .WithPortBinding(0, PostgreSqlBuilder.PostgreSqlPort)
            .WithCreateParameterModifier(parameters =>
            {
                var ports = parameters.HostConfig?.PortBindings;
                if (ports == null || ports.Count != 1 || ports.Values.Single().Count != 1)
                    throw new InvalidOperationException("Expected one PostgreSQL binding.");
                ports.Values.Single().Single().HostIP = "127.0.0.1";
            }).Build();
    }
}
