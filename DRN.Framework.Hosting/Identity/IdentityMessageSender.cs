using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal sealed class IdentityMessageSender<TUser>(IEmailSender transport, IOptions<IdentityConfirmationOptions> options)
    : IEmailSender<TUser> where TUser : class
{
    internal bool UsesSmtpTransport => transport is SmtpEmailSender;

    public Task SendConfirmationLinkAsync(TUser user, string email, string confirmationLink) =>
        transport.SendEmailAsync(email, options.Value.Subject,
            $"Please confirm your account by <a href='{confirmationLink}'>clicking here</a>. If you didn't request this, you can ignore this email.");

    public Task SendPasswordResetLinkAsync(TUser user, string email, string resetLink) =>
        transport.SendEmailAsync(email, "Reset your password",
            $"Please reset your password by <a href='{resetLink}'>clicking here</a>. If you didn't request a password reset, you can ignore this email.");

    public Task SendPasswordResetCodeAsync(TUser user, string email, string resetCode) =>
        transport.SendEmailAsync(email, "Reset your password",
            $"Please reset your password using the following code: {resetCode}. If you didn't request a password reset, you can ignore this email.");
}
