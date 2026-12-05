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
        if (string.IsNullOrWhiteSpace(FromAddress) || FromAddress.Any(char.IsControl) ||
            !MailboxAddress.TryParse(FromAddress, out var mailbox) || mailbox is null || FromAddress != $"noreply@{mailbox.Domain}")
            throw ExceptionFor.Configuration("Set Smtp:FromAddress to a single noreply@<domain> address.");

        var domain = mailbox.Domain;
        if (string.IsNullOrEmpty(domain) || Uri.CheckHostName(domain) != UriHostNameType.Dns || domain.EndsWith('.'))
            throw ExceptionFor.Configuration("Set Smtp:FromAddress to a noreply address with a valid DNS domain.");
        if (!development && (!domain.Contains('.') || domain.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                             domain.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
                             domain.Equals("localhost.localdomain", StringComparison.OrdinalIgnoreCase)))
            throw ExceptionFor.Configuration("Set Smtp:FromAddress to a noreply address on a non-local domain.");
    }

    internal void Validate(bool development)
    {
        ValidateFromAddress(development);
        if (Uri.CheckHostName(Host) == UriHostNameType.Unknown || Port is < 1 or > 65535)
            throw ExceptionFor.Configuration("Set Smtp:Host and Smtp:Port to a valid SMTP endpoint.");

        var localPlaintext = development && Security == SecureSocketOptions.None &&
                             (string.Equals(Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                              (IPAddress.TryParse(Host, out var ip) && IPAddress.IsLoopback(ip)));
        if (!localPlaintext && Security is not (SecureSocketOptions.StartTls or SecureSocketOptions.SslOnConnect))
            throw ExceptionFor.Configuration("SMTP requires StartTls or SslOnConnect. Plaintext is limited to local development.");

        var hasUsername = !string.IsNullOrWhiteSpace(Username);
        var hasPassword = !string.IsNullOrWhiteSpace(Password);
        if (hasUsername != hasPassword || (localPlaintext && hasUsername))
            throw ExceptionFor.Configuration("SMTP authentication requires both credentials and an encrypted connection.");
    }
}
