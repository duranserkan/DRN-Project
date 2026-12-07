using System.Globalization;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.SharedKernel.Attributes;
using Testcontainers.Mailpit;

namespace DRN.Framework.Testing.Contexts.Mailpit;

public sealed class MailpitInbox
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    internal MailpitInbox(MailpitContainer container)
    {
        WebAddress = new Uri(container.GetWebAddress());
        SmtpHost = container.Hostname;
        SmtpPort = container.SmtpPort;
    }

    [Sensitive(false, Justification = "Local Mailpit UI root without credentials, message IDs or query parameters.")]
    public Uri WebAddress { get; }
    [Sensitive]
    public string SmtpHost { get; }
    public int SmtpPort { get; }

    internal Dictionary<string, string?> SmtpConfiguration(string? sender = null) => new()
    {
        [$"{SmtpEmailSettings.Section}:Enabled"] = "true",
        [$"{SmtpEmailSettings.Section}:Host"] = SmtpHost,
        [$"{SmtpEmailSettings.Section}:Port"] = SmtpPort.ToString(CultureInfo.InvariantCulture),
        [$"{SmtpEmailSettings.Section}:FromAddress"] = string.IsNullOrWhiteSpace(sender) ? "noreply@localhost" : sender,
        [$"{SmtpEmailSettings.Section}:Security"] = "None",
        [$"{SmtpEmailSettings.Section}:Username"] = "",
        [$"{SmtpEmailSettings.Section}:Password"] = ""
    };

    public async Task<IReadOnlyList<MailpitMessageSummary>> GetMessagesAsync(int start = 0, int limit = 50,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var url = new Uri(WebAddress, string.Create(CultureInfo.InvariantCulture, $"api/v1/messages?start={start}&limit={limit}"));
        var page = await Client.GetFromJsonAsync<MessagePage>(url, cancellationToken);
        return page?.Messages ?? throw new InvalidDataException("Mailpit returned an invalid message list.");
    }

    public async Task<MailpitMessage> GetMessageAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (id is "." or "..") throw new ArgumentException("Expected a Mailpit message ID.", nameof(id));
        var url = new Uri(WebAddress, $"api/v1/message/{Uri.EscapeDataString(id)}");
        return await Client.GetFromJsonAsync<MailpitMessage>(url, cancellationToken)
               ?? throw new InvalidDataException("Mailpit returned an invalid message.");
    }

    public async Task<MailpitMessageSummary> WaitForMessageAsync(Func<MailpitMessageSummary, bool> matches,
        TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(matches);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        const int pageSize = 50;
        while (true)
        {
            var start = 0;
            IReadOnlyList<MailpitMessageSummary> page;
            do
            {
                page = await GetMessagesAsync(start, pageSize, deadline.Token);
                if (page.FirstOrDefault(matches) is { } message) return message;
                start += pageSize;
            } while (page.Count >= pageSize);
            await Task.Delay(50, deadline.Token);
        }
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        using var response = await Client.DeleteAsync(new Uri(WebAddress, "api/v1/messages"), cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private sealed class MessagePage(List<MailpitMessageSummary> messages)
    {
        public List<MailpitMessageSummary> Messages { get; } = messages;
    }
}

public class MailpitMessageSummary
{
    public required string Id { get; init; }
    [Personal]
    public MailpitAddress? From { get; init; }
    [Personal]
    public MailpitAddress[] To { get => field; init => field = value ?? []; } = [];
    [Sensitive]
    public required string Subject { get; init; }
}

public sealed class MailpitMessage : MailpitMessageSummary
{
    [Sensitive]
    public required string Html { get; init; }
    [Sensitive]
    public required string Text { get; init; }
}

public sealed class MailpitAddress
{
    [Personal]
    public required string Address { get; init; }
}
