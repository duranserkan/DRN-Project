using MailKit.Net.Smtp;
using Microsoft.AspNetCore.Identity.UI.Services;
using MimeKit;

namespace DRN.Framework.Hosting.Identity;

internal enum SmtpDeliveryStage { Compose, Connect, Authenticate, Send, Disconnect }

internal sealed class SmtpDeliveryException(SmtpDeliveryStage stage) : InvalidOperationException("Identity email delivery failed.")
{
    public SmtpDeliveryStage Stage { get; } = stage;
}

internal sealed class SmtpEmailSender(SmtpEmailSettings settings, IHttpContextAccessor? httpContext = null,
    CancellationToken applicationStopping = default) : IEmailSender
{
    private const int DeliveryTimeoutMilliseconds = 30_000;

    public async Task SendEmailAsync(string email, string subject, string htmlMessage)
    {
        var stage = SmtpDeliveryStage.Compose;
        var requestAborted = httpContext?.HttpContext?.RequestAborted ?? default;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(requestAborted, applicationStopping);
        deadline.CancelAfter(DeliveryTimeoutMilliseconds);
        var token = deadline.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(email) || email.Any(char.IsControl) ||
                !MailboxAddress.TryParse(email, out var recipient) || recipient is null ||
                !string.IsNullOrEmpty(recipient.Name) || recipient.Route.Count != 0 || recipient.Address != email)
                throw new SmtpDeliveryException(stage);

            using var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse(settings.FromAddress));
            message.To.Add(recipient);
            message.Subject = subject;
            message.Body = new TextPart("html") { Text = htmlMessage };

            stage = SmtpDeliveryStage.Connect;
            using var smtp = new SmtpClient { Timeout = DeliveryTimeoutMilliseconds };
            await smtp.ConnectAsync(settings.Host, settings.Port, settings.Security, token);
            if (!string.IsNullOrWhiteSpace(settings.Username))
            {
                stage = SmtpDeliveryStage.Authenticate;
                await smtp.AuthenticateAsync(settings.Username, settings.Password!, token);
            }
            stage = SmtpDeliveryStage.Send;
            await smtp.SendAsync(new SmtpSendRequest(message), token);
            stage = SmtpDeliveryStage.Disconnect;
            await smtp.DisconnectAsync(true, token);
        }
        catch (Exception) when (stage == SmtpDeliveryStage.Disconnect)
        {
            // The relay accepted the message before QUIT. Reporting failure can trigger duplicate mail.
        }
        catch (OperationCanceledException) when (requestAborted.IsCancellationRequested || applicationStopping.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Transport and MIME errors can include recipients or server-echoed message content.
            throw new SmtpDeliveryException(stage);
        }
    }
}
