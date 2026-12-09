using System.Net;
using DRN.Framework.SharedKernel;
using DRN.Framework.SharedKernel.Attributes;
using MailKit.Security;
using MimeKit;

namespace DRN.Framework.Hosting.Identity;

[Config(SmtpEmailSettings.Section)]
public sealed class SmtpEmailSettings
{
    public const string Section = "Smtp";
    public bool Enabled { get; init; }
    [Sensitive]
    public string Host { get; init; } = "";
    public int Port { get; init; }
    [Personal]
    public string FromAddress { get; init; } = "";
    [Personal]
    public string? Username { get; init; }
    [Sensitive]
    public string? Password { get; init; }
    public SecureSocketOptions Security { get; init; } = SecureSocketOptions.StartTls;

    internal void ValidateFromAddress(bool development)
    {
        const string invalidMailbox = "Set Smtp:FromAddress to a single valid mailbox address.";
        if (string.IsNullOrWhiteSpace(FromAddress))
            throw ExceptionFor.Configuration(invalidMailbox);

        var hasForbiddenCharacters = FromAddress.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '"' or '\\');
        if (hasForbiddenCharacters || !MailboxAddress.TryParse(FromAddress, out var mailbox))
            throw ExceptionFor.Configuration(invalidMailbox);

        var isBareMailbox = string.IsNullOrEmpty(mailbox.Name) && mailbox.Route.Count == 0 && mailbox.Address == FromAddress;
        var atIndex = mailbox.Address.IndexOf('@');
        var hasSingleSeparator = atIndex > 0 && atIndex == mailbox.Address.LastIndexOf('@');
        if (!isBareMailbox || !hasSingleSeparator)
            throw ExceptionFor.Configuration(invalidMailbox);

        var domain = mailbox.Domain;
        var isDnsDomain = !string.IsNullOrEmpty(domain) && Uri.CheckHostName(domain) == UriHostNameType.Dns && !domain.EndsWith('.');
        if (!isDnsDomain)
            throw ExceptionFor.Configuration("Set Smtp:FromAddress to a mailbox address with a valid DNS domain.");

        if (development) return;

        var isLocalDomain = !domain.Contains('.') ||
                            domain.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                            domain.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
                            domain.Equals("localhost.localdomain", StringComparison.OrdinalIgnoreCase);
        if (isLocalDomain)
            throw ExceptionFor.Configuration("Set Smtp:FromAddress to a mailbox address on a non-local domain.");
    }

    internal void Validate(bool development)
    {
        ValidateFromAddress(development);
        if (Uri.CheckHostName(Host) == UriHostNameType.Unknown || Port is < 1 or > 65535)
            throw ExceptionFor.Configuration("Set Smtp:Host and Smtp:Port to a valid SMTP endpoint.");

        var isLoopbackHost = string.Equals(Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                             (IPAddress.TryParse(Host, out var ip) && IPAddress.IsLoopback(ip));
        var localPlaintext = development && Security == SecureSocketOptions.None && isLoopbackHost;
        if (!localPlaintext && Security is not (SecureSocketOptions.StartTls or SecureSocketOptions.SslOnConnect))
            throw ExceptionFor.Configuration("SMTP requires StartTls or SslOnConnect. Plaintext is limited to local development.");

        var hasUsername = !string.IsNullOrWhiteSpace(Username);
        var hasPassword = !string.IsNullOrWhiteSpace(Password);
        if (hasUsername != hasPassword || (localPlaintext && hasUsername))
            throw ExceptionFor.Configuration("SMTP authentication requires both credentials and an encrypted connection.");
    }
}
