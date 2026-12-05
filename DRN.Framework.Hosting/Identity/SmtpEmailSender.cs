using MailKit.Net.Smtp;
using Microsoft.AspNetCore.Identity.UI.Services;
using MimeKit;

namespace DRN.Framework.Hosting.Identity;

internal sealed class SmtpEmailSender(SmtpEmailSettings settings) : IEmailSender
{
    public async Task SendEmailAsync(string email, string subject, string htmlMessage)
    {
        try
        {
            using var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse(settings.FromAddress));
            message.To.Add(MailboxAddress.Parse(email));
            message.Subject = subject;
            message.Body = new TextPart("html") { Text = htmlMessage };

            using var smtp = new SmtpClient();
            await smtp.ConnectAsync(settings.Host, settings.Port, settings.Security);
            if (!string.IsNullOrWhiteSpace(settings.Username))
                await smtp.AuthenticateAsync(settings.Username, settings.Password!);
            await smtp.SendAsync(new SmtpSendRequest(message));
            await smtp.DisconnectAsync(true);
        }
        catch (Exception)
        {
            // Transport and MIME errors can include recipients or server-echoed message content.
            throw new InvalidOperationException("Identity email delivery failed.");
        }
    }
}
