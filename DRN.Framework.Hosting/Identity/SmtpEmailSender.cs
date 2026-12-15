using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Logging.Diagnostics;
using MailKit.Net.Smtp;
using Microsoft.AspNetCore.Identity.UI.Services;
using MimeKit;

namespace DRN.Framework.Hosting.Identity;

public enum SmtpDeliveryStage { Compose, Connect, Authenticate, Send }

public sealed class SmtpDeliveryException : InvalidOperationException
{
    internal SmtpDeliveryException(SmtpDeliveryStage stage, int? status = null) : base("Identity email delivery failed.")
    {
        Stage = stage;
        Status = status;
    }

    public SmtpDeliveryStage Stage { get; }
    public int? Status { get; }

    internal IdentityEmailDeliveryWarning GetDeliveryWarning(IScopedLog? log)
    {
        try
        {
            log?.Add("SmtpDeliveryStage", Stage.ToString());
            if (Status is { } status)
                log?.Add("SmtpStatusCode", status, exemptionReason: "Numeric SMTP reply status from MailKit.");
        }
        catch (Exception) { /* The sanitized warning is still available if the diagnostic sink fails. */ }
        return new(Stage);
    }
}

internal sealed class SmtpEmailSender(SmtpEmailSettings settings, IHttpContextAccessor httpContext, TimeSpan timeout) : IEmailSender
{
    public Task SendEmailAsync(string email, string subject, string htmlMessage) =>
        SendMultipartAsync(email, subject, htmlMessage, null);

    internal async Task SendMultipartAsync(string email, string subject, string htmlMessage, string? plainText)
    {
        var requestAborted = httpContext.HttpContext?.RequestAborted ?? default;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        deadline.CancelAfter(timeout);
        requestAborted.ThrowIfCancellationRequested();
        using var message = new MimeMessage();
        try
        {
            if (string.IsNullOrWhiteSpace(email) || email.Any(char.IsControl) ||
                !MailboxAddress.TryParse(email, out var recipient) ||
                !string.IsNullOrEmpty(recipient.Name) || recipient.Route.Count != 0 || recipient.Address != email)
                throw new SmtpDeliveryException(SmtpDeliveryStage.Compose);

            message.From.Add(MailboxAddress.Parse(settings.FromAddress));
            message.To.Add(recipient);
            message.Subject = subject;
            message.Body = new BodyBuilder { HtmlBody = htmlMessage, TextBody = plainText }.ToMessageBody();
        }
        catch (Exception ex) when (ex is not SmtpDeliveryException)
        {
            // MIME errors can include the recipient or message content.
            throw new SmtpDeliveryException(SmtpDeliveryStage.Compose);
        }
        await DeliverAsync(message, deadline.Token, requestAborted);
    }

    private async Task DeliverAsync(MimeMessage message, CancellationToken token, CancellationToken requestAborted)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                await SendAttemptAsync(message, token, requestAborted);
                return;
            }
            // Only an explicit temporary rejection is safe to retry.
            catch (SmtpDeliveryException ex) when (attempt < maxAttempts && ex.Status is >= 400 and < 500)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt), token);
                }
                catch (OperationCanceledException) when (!requestAborted.IsCancellationRequested)
                {
                    throw new SmtpDeliveryException(ex.Stage);
                }
            }
        }
    }

    private async Task SendAttemptAsync(MimeMessage message, CancellationToken token, CancellationToken requestAborted)
    {
        var stage = SmtpDeliveryStage.Connect;
        var accepted = false;
        try
        {
            using var smtp = new SmtpClient { Timeout = (int)Math.Min(timeout.TotalMilliseconds, int.MaxValue) };
            await smtp.ConnectAsync(settings.Host, settings.Port, settings.Security, token);
            if (!string.IsNullOrWhiteSpace(settings.Username))
            {
                stage = SmtpDeliveryStage.Authenticate;
                await smtp.AuthenticateAsync(settings.Username, settings.Password!, token);
            }
            stage = SmtpDeliveryStage.Send;
            await smtp.SendAsync(new SmtpSendRequest(message), token);
            accepted = true;
            await smtp.DisconnectAsync(true, token);
        }
        catch (Exception) when (accepted)
        {
            // A failed disconnect cannot undo delivery.
        }
        catch (OperationCanceledException) when (requestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (SmtpCommandException ex)
        {
            throw new SmtpDeliveryException(stage, (int)ex.StatusCode);
        }
        catch (Exception)
        {
            throw new SmtpDeliveryException(stage);
        }
    }
}
