using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Logging.Diagnostics;
using MailKit.Net.Smtp;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.Options;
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

internal sealed class SmtpEmailSender(SmtpEmailSettings settings, IHttpContextAccessor? httpContext = null,
    IOptions<IdentityConfirmationOptions>? confirmationOptions = null, CancellationToken applicationStopping = default) : IEmailSender
{
    private const int DefaultDeliveryTimeoutMilliseconds = 30_000;

    internal static (TimeSpan Deadline, int SmtpTimeoutMilliseconds) ResolveDeliveryTimeout(TimeSpan? configuredTimeout)
    {
        var timeout = configuredTimeout ?? TimeSpan.FromMilliseconds(DefaultDeliveryTimeoutMilliseconds);
        if (timeout.TotalMilliseconds is < 1 or > uint.MaxValue - 1)
            timeout = TimeSpan.FromMilliseconds(DefaultDeliveryTimeoutMilliseconds);
        var smtpTimeoutMilliseconds = (int)Math.Clamp(timeout.TotalMilliseconds, 1, int.MaxValue);
        return (timeout, smtpTimeoutMilliseconds);
    }

    public Task SendEmailAsync(string email, string subject, string htmlMessage) =>
        SendMultipartAsync(email, subject, htmlMessage, null);

    internal async Task SendMultipartAsync(string email, string subject, string htmlMessage, string? plainText)
    {
        var accepted = false;
        var requestAborted = httpContext?.HttpContext?.RequestAborted ?? default;
        var (timeout, smtpTimeoutMilliseconds) = ResolveDeliveryTimeout(confirmationOptions?.Value.ResendDeliveryTimeout);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(requestAborted, applicationStopping);
        deadline.CancelAfter(timeout);
        var token = deadline.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(email) || email.Any(char.IsControl) ||
                !MailboxAddress.TryParse(email, out var recipient) ||
                !string.IsNullOrEmpty(recipient.Name) || recipient.Route.Count != 0 || recipient.Address != email)
                throw new SmtpDeliveryException(SmtpDeliveryStage.Compose);

            using var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse(settings.FromAddress));
            message.To.Add(recipient);
            message.Subject = subject;
            message.Body = new BodyBuilder { HtmlBody = htmlMessage, TextBody = plainText }.ToMessageBody();

            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    using var smtp = new SmtpClient { Timeout = smtpTimeoutMilliseconds };
                    await DeliverAsync(SmtpDeliveryStage.Connect, () => smtp.ConnectAsync(settings.Host, settings.Port, settings.Security, token), requestAborted);
                    if (!string.IsNullOrWhiteSpace(settings.Username))
                        await DeliverAsync(SmtpDeliveryStage.Authenticate, () => smtp.AuthenticateAsync(settings.Username, settings.Password!, token), requestAborted);
                    await DeliverAsync(SmtpDeliveryStage.Send, () => smtp.SendAsync(new SmtpSendRequest(message), token), requestAborted);
                    accepted = true;
                    await smtp.DisconnectAsync(true, token);
                    return;
                }
                catch (SmtpDeliveryException ex) when (!accepted && attempt < 2 && ex.Status is >= 400 and < 500)
                {
                    // Retry only an explicit temporary rejection. A lost connection can follow acceptance.
                    var delay = TimeSpan.FromSeconds(1 << attempt);
                    await DeliverAsync(ex.Stage, () => Task.Delay(delay, token), requestAborted);
                }
            }
        }
        catch (Exception) when (accepted)
        {
            // The relay accepted the message before QUIT. Reporting failure can trigger duplicate mail.
        }
        catch (OperationCanceledException) when (requestAborted.IsCancellationRequested || applicationStopping.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not SmtpDeliveryException)
        {
            // Transport and MIME errors can include recipients or server-echoed message content.
            throw new SmtpDeliveryException(SmtpDeliveryStage.Compose);
        }
    }

    private async Task DeliverAsync(SmtpDeliveryStage stage, Func<Task> operation, CancellationToken requestAborted)
    {
        try
        {
            await operation();
        }
        catch (OperationCanceledException) when (requestAborted.IsCancellationRequested || applicationStopping.IsCancellationRequested)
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
