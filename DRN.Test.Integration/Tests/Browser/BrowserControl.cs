using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Settings.Conventions;

namespace DRN.Test.Integration.Tests.Browser;

// Private test-runner channel. The application and browser never receive an extra HTTP endpoint.
internal static class BrowserControl
{
    internal static string PrivateDirectory()
    {
        var path = Environment.GetEnvironmentVariable("DRN_BROWSER_DIRECTORY");
        if (OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            Path.GetFullPath(path) != path || Directory.Exists(MountedSettingsConventions.DefaultMountDirectory))
            throw new InvalidOperationException("Expected a private runner directory without mounted settings.");

        for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
            if (directory.LinkTarget != null) throw new InvalidOperationException("Linked runner directory.");
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        if (File.GetUnixFileMode(path) != ownerOnly)
            throw new InvalidOperationException("Insecure runner directory.");

        foreach (var variable in new[] { "HOME", "DOTNET_CLI_HOME", "TMPDIR", AppConstants.LocalAppDataPathEnvVariable, AppConstants.TempPathEnvVariable })
        {
            var value = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrEmpty(value) || !Path.IsPathFullyQualified(value) ||
                !(Path.GetFullPath(value) + '/').StartsWith(path + '/', StringComparison.Ordinal))
                throw new InvalidOperationException("Expected disposable runner paths.");
        }
        return path;
    }

    internal static async Task RunAsync(string directory, Dictionary<string, BrowserAccounts> suites,
        List<BrowserSelector> inventory, CancellationToken token)
    {
        var origins = suites.ToDictionary(item => item.Key, item => item.Value.Origin.AbsoluteUri);
        if (origins.Values.Distinct().Count() != suites.Count)
            throw new InvalidOperationException("Browser hosts must have different origins.");

        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(Path.Combine(directory, "host.sock")));
        listener.Listen(8);
        using (File.Open(Path.Combine(directory, "ready"), FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        while (true)
        {
            using var client = await listener.AcceptAsync(token);
            await using var stream = new NetworkStream(client);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            var stage = "request";
            try
            {
                var request = await ReadAsync(stream, deadline.Token);
                stage = request.Operation switch
                {
                    "confirm" or "reset" or "replacement" => "mail",
                    "account" => "account",
                    "totp" => "authenticator",
                    "compilation" => "render",
                    _ => "control"
                };
                object result = request.Operation switch
                {
                    "inventory" => inventory,
                    "origins" => origins,
                    "compilation" => await BrowserCompilation.RenderAsync(suites["shell"].Services),
                    "stop" => true,
                    _ => await suites[request.Suite].ResolveAsync(request.Operation, request.Slot, request.Value, deadline.Token)
                };
                await WriteAsync(stream, new Reply(result, null), deadline.Token);
                if (request.Operation == "stop") return;
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                // Never echo the request, SMTP body, parser excerpts or underlying exception.
                await WriteAsync(stream, new Reply(null, stage), token);
                throw new InvalidOperationException("Browser operation failed.");
            }
        }
    }

    private static async Task<Command> ReadAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[2048];
        var length = 0;
        while (length < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(length), token);
            if (count == 0) break;
            length += count;
            if (buffer[length - 1] == '\n')
                return JsonSerializer.Deserialize<Command>(buffer.AsSpan(0, length), JsonSerializerOptions.Web)
                       ?? throw new InvalidDataException();
        }
        throw new InvalidDataException("Expected a bounded JSON line.");
    }

    private static async Task WriteAsync(NetworkStream stream, Reply response, CancellationToken token)
    {
        await JsonSerializer.SerializeAsync(stream, response, JsonSerializerOptions.Web, token);
        await stream.WriteAsync("\n"u8.ToArray(), token);
    }

    private sealed record Command(string Operation, string Suite, string Slot, [property: Sensitive] string? Value)
    {
        public override string ToString() => nameof(Command);
    }

    private sealed record Reply(
        [property: Sensitive, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? Result,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error)
    {
        public override string ToString() => nameof(Reply);
    }
}
