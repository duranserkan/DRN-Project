using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal sealed class IdentityMessageSender<TUser>(IEmailSender transport, IOptions<IdentityConfirmationOptions> options)
    : IEmailSender<TUser> where TUser : class
{
    internal bool UsesSmtpTransport => transport is SmtpEmailSender;

    public Task SendConfirmationLinkAsync(TUser user, string email, string confirmationLink) =>
        SendAsync(email, options.Value.Subject,
            $"<a href='{confirmationLink}'>Confirm your email address</a>. If you didn't request this, you can ignore this email.",
            $"Confirm your email address\n{WebUtility.HtmlDecode(confirmationLink)}\nIf you didn't request this, you can ignore this email.");

    public Task SendPasswordResetLinkAsync(TUser user, string email, string resetLink) =>
        SendAsync(email, "Reset your password",
            $"<a href='{resetLink}'>Reset your password</a>. If you didn't request this, you can ignore this email.",
            $"Reset your password\n{WebUtility.HtmlDecode(resetLink)}\nIf you didn't request this, you can ignore this email.");

    public Task SendPasswordResetCodeAsync(TUser user, string email, string resetCode) =>
        SendAsync(email, "Set or reset your password",
            $"<p>Enter this code to set or reset your password.</p><pre>{resetCode}</pre><p>If you didn't request this, ignore this email.</p>",
            $"Enter this code to set or reset your password.\n\n{WebUtility.HtmlDecode(resetCode)}\n\nIf you didn't request this, ignore this email.");

    internal Task NotifyChangeAsync(string email)
    {
        const string notice = "A change to your sign-in email was requested. If this was not you, contact support and secure your account.";
        return SendAsync(email, "Email change requested", notice, notice);
    }

    private Task SendAsync(string email, string subject, string html, string text) => transport is SmtpEmailSender smtp
        ? smtp.SendMultipartAsync(email, subject, html, text)
        : transport.SendEmailAsync(email, subject, html);
}
