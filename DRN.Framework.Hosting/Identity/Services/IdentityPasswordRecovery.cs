// This file is licensed to you under the MIT license.

using System.Text;
using System.Text.Encodings.Web;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity.Services;

/// <summary>Password recovery shared by Identity API actions and browser forms.</summary>
public static class IdentityPasswordRecovery
{
    public const int MaxResetCodeLength = 8192;
    public const int MaxNewPasswordLength = 1024;
    internal readonly record struct DeliveryResult(bool Delivered, IdentityEmailDeliveryWarning? Warning = null);

    public static async Task SendCodeAsync<TUser>(HttpContext context, UserManager<TUser> users, IEmailSender<TUser> sender, string? email)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(sender);
        if (string.IsNullOrWhiteSpace(email)) return;
        var result = await DeliverCodeAsync(context, users, sender, email);
        RecordDeliveryWarning(context, result.Warning);
    }

    /// <summary>Dispatches a password reset code for an already-loaded confirmed user without re-querying the store.</summary>
    public static async Task SendCodeAsync<TUser>(HttpContext context, UserManager<TUser> users, IEmailSender<TUser> sender, TUser user)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(user);
        var result = await DeliverCodeForUserAsync(context, users, sender, user);
        RecordDeliveryWarning(context, result.Warning);
    }

    internal static async Task<DeliveryResult> DeliverCodeAsync<TUser>(
        HttpContext context, UserManager<TUser> users, IEmailSender<TUser> sender, string email)
        where TUser : class
    {
        var user = await FindConfirmedUserAsync(users, email);
        return user == null ? default : await DeliverCodeForUserAsync(context, users, sender, user);
    }

    private static async Task<DeliveryResult> DeliverCodeForUserAsync<TUser>(
        HttpContext context, UserManager<TUser> users, IEmailSender<TUser> sender, TUser user)
        where TUser : class
    {
        if (!await users.IsEmailConfirmedAsync(user))
            return default;

        var recipient = await users.GetEmailAsync(user);
        if (string.IsNullOrEmpty(recipient))
        {
            await users.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed", "password_reset_dispatch_failed", LogLevel.Warning, context);
            return new(false, IdentityEmailDeliveryWarning.MissingStoredEmail);
        }

        var token = await users.GeneratePasswordResetTokenAsync(user);
        var code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
        context.RequestAborted.ThrowIfCancellationRequested();
        try
        {
            await IdentityEmailDelivery.SendAsync(context, () => sender.SendPasswordResetCodeAsync(user, recipient, HtmlEncoder.Default.Encode(code)));
            await users.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "dispatched", "password_reset_dispatched", LogLevel.Information, context);
            return new(true);
        }
        catch (SmtpDeliveryException ex)
        {
            await users.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed", "password_reset_dispatch_failed", LogLevel.Warning, context);
            return new(false, ex.GetDeliveryWarning(GetLog(context)));
        }
    }

    private static void RecordDeliveryWarning(HttpContext context, IdentityEmailDeliveryWarning? warning)
    {
        if (warning is not { } deliveryWarning) return;
        try { GetLog(context)?.AddWarning(deliveryWarning.GetMessage(isRecovery: true)); }
        catch (Exception) { /* Recovery acknowledgements must survive a failing diagnostic sink. */ }
    }

    public static async Task<IdentityResult> ResetAsync<TUser>(UserManager<TUser> users, string? email, string? resetCode,
        string newPassword, HttpContext? httpContext = null)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(newPassword);
        if (!IdentityApiHelper.IsValidEmail(email) || string.IsNullOrWhiteSpace(resetCode) || resetCode.Length > MaxResetCodeLength)
            return await FailAsync(null);
        if (newPassword.Length > MaxNewPasswordLength)
            return await FailAsync(null, IdentityResult.Failed(new IdentityError
            {
                Code = "PasswordTooLong",
                Description = $"Passwords must be at most {MaxNewPasswordLength} characters."
            }));
        var user = await FindConfirmedUserAsync(users, email);
        if (user == null)
            return await FailAsync(null);

        try
        {
            var token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(resetCode));
            var result = await users.ResetPasswordAsync(user, token, newPassword);
            if (!result.Succeeded)
                return await FailAsync(user, result);

            await users.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "completed", "password_reset_completed", LogLevel.Information, httpContext);
            return result;
        }
        catch (FormatException)
        {
            return await FailAsync(user);
        }

        async Task<IdentityResult> FailAsync(TUser? target, IdentityResult? failure = null)
        {
            await users.LogIdentityEventAsync(target, HostingLogEvents.IdentityRecovery, "failed", "password_reset_failed", LogLevel.Warning, httpContext);
            return failure ?? IdentityResult.Failed(users.ErrorDescriber.InvalidToken());
        }
    }

    private static async Task<TUser?> FindConfirmedUserAsync<TUser>(UserManager<TUser> users, string email) where TUser : class
    {
        var user = await users.FindByEmailAsync(email);
        return user != null && await users.IsEmailConfirmedAsync(user) ? user : null;
    }

    private static IScopedLog? GetLog(HttpContext context) => context.Features.Get<IScopedLog>() ?? ScopeContext.Log;
}
