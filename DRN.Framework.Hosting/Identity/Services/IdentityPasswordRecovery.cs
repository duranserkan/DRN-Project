// This file is licensed to you under the MIT license.

using System.Text;
using System.Text.Encodings.Web;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;

namespace DRN.Framework.Hosting.Identity.Services;

/// <summary>Password recovery shared by Identity API actions and browser forms.</summary>
public static class IdentityPasswordRecovery
{
    public static async Task SendCodeAsync<TUser>(HttpContext context, UserManager<TUser> users, IEmailSender<TUser> sender, string email)
        where TUser : class
    {
        var user = await FindConfirmedUserAsync(users, email);
        if (user == null) return;

        var recipient = await users.GetEmailAsync(user);
        if (string.IsNullOrEmpty(recipient))
        {
            ScopeContext.Log.AddWarning("Password reset email skipped because the account has no stored email address.");
            return;
        }

        var token = await users.GeneratePasswordResetTokenAsync(user);
        var code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
        try
        {
            await IdentityEmailDelivery.SendAsync(context, () => sender.SendPasswordResetCodeAsync(user, recipient, HtmlEncoder.Default.Encode(code)));
        }
        catch (SmtpDeliveryException ex)
        {
            ScopeContext.Log.AddWarning($"Password reset email delivery failed during {ex.Stage}.");
        }
    }

    public static async Task<IdentityResult> ResetAsync<TUser>(UserManager<TUser> users, string email, string resetCode, string newPassword)
        where TUser : class
    {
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
}
