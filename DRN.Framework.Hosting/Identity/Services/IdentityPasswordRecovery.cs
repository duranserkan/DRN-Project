// This file is licensed to you under the MIT license.

using System.Text;
using System.Text.Encodings.Web;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;

namespace DRN.Framework.Hosting.Identity.Services;

/// <summary>Password recovery shared by Identity API actions and browser forms.</summary>
public static class IdentityPasswordRecovery
{
    public const int MaxResetCodeLength = 8192;
    public const int MaxNewPasswordLength = 1024;

    public static async Task SendCodeAsync<TUser>(HttpContext context, UserManager<TUser> users, IEmailSender<TUser> sender, string? email)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(sender);
        if (string.IsNullOrWhiteSpace(email)) return;
        var warning = await DeliverCodeAsync(context, users, sender, email);
        if (warning is { } deliveryWarning)
        {
            try { GetLog(context)?.AddWarning(deliveryWarning.GetMessage(isRecovery: true)); }
            catch (Exception) { /* Recovery acknowledgements must survive a failing diagnostic sink. */ }
        }
    }

    internal static async Task<IdentityEmailDeliveryWarning?> DeliverCodeAsync<TUser>(
        HttpContext context, UserManager<TUser> users, IEmailSender<TUser> sender, string email)
        where TUser : class
    {
        var user = await FindConfirmedUserAsync(users, email);
        if (user == null) return null;

        var recipient = await users.GetEmailAsync(user);
        if (string.IsNullOrEmpty(recipient))
            return IdentityEmailDeliveryWarning.MissingStoredEmail;

        var token = await users.GeneratePasswordResetTokenAsync(user);
        var code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
        context.RequestAborted.ThrowIfCancellationRequested();
        try
        {
            await IdentityEmailDelivery.SendAsync(context, () => sender.SendPasswordResetCodeAsync(user, recipient, HtmlEncoder.Default.Encode(code)));
            return null;
        }
        catch (SmtpDeliveryException ex)
        {
            return ex.GetDeliveryWarning(GetLog(context));
        }
    }

    public static async Task<IdentityResult> ResetAsync<TUser>(UserManager<TUser> users, string? email, string? resetCode, string newPassword)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(newPassword);
        if (!IdentityApiHelper.IsValidEmail(email) || string.IsNullOrWhiteSpace(resetCode) || resetCode.Length > MaxResetCodeLength)
            return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());
        if (newPassword.Length > MaxNewPasswordLength)
            return IdentityResult.Failed(new IdentityError { Code = "PasswordTooLong", Description = $"Passwords must be at most {MaxNewPasswordLength} characters." });
        var user = await FindConfirmedUserAsync(users, email);
        if (user == null) return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());

        try
        {
            var token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(resetCode));
            return await users.ResetPasswordAsync(user, token, newPassword);
        }
        catch (FormatException)
        {
            return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());
        }
    }

    private static async Task<TUser?> FindConfirmedUserAsync<TUser>(UserManager<TUser> users, string email) where TUser : class
    {
        var user = await users.FindByEmailAsync(email);
        return user != null && await users.IsEmailConfirmedAsync(user) ? user : null;
    }

    private static IScopedLog? GetLog(HttpContext context) => context.Features.Get<IScopedLog>() ?? ScopeContext.Log;
}
