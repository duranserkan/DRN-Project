using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DRN.Framework.Testing.Contexts.Postgres;
using DRN.Test.Integration.Helpers;
using Npgsql;
using Testcontainers.PostgreSql;

namespace DRN.Test.BrowserHost;

internal static class Program
{
    private static async Task<int> Main()
    {
        var directory = BrowserControl.PrivateDirectory();
        // Allow startup, privacy probes and the full browser budget, plus orderly disposal.
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Cancel);
        using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Cancel);
        var token = deadline.Token;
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
            using var lax = NewContext();
            using var identity = NewContext();
            using var profile = NewContext();
            using var admin = NewContext();
            var suites = new Dictionary<string, BrowserAccounts>(StringComparer.Ordinal);
            HashSet<RazorSelector>? development = null;
            await StartSuiteAsync(shell, "shell");
            await StartSuiteAsync(lax, "lax");
            await StartSuiteAsync(identity, "identity");
            await StartSuiteAsync(profile, "profile");
            await StartSuiteAsync(admin, "admin");

            stage = "browser control";
            await BrowserControl.RunAsync(directory, suites, token);
            stage = "host teardown";
            return 0;

            // Context startup scans the declaring assembly. This executable has no integration startup jobs.
            static DrnTestContext NewContext() => new(((Func<Task<int>>)Main).Method);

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
            await failure.WriteAsync(Encoding.UTF8.GetBytes(stage), CancellationToken.None);
            return 1;
        }

        void Cancel(PosixSignalContext signal)
        {
            signal.Cancel = true;
            deadline.Cancel();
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
