// This file is licensed to you under the MIT license.

using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Logging;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity.Services;

/// <summary>Password recovery shared by Identity API actions and browser forms.</summary>
public static class IdentityPasswordRecovery
{
    public const int MaxResetCodeLength = 8192;
    public const int MaxNewPasswordLength = 1024;
    internal const string PasswordTooLongCode = "PasswordTooLong";
    internal static readonly string PasswordTooLongMessage = $"Passwords must be at most {MaxNewPasswordLength} characters.";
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
        HttpContext context, UserManager<TUser> users, IEmailSender<TUser> sender, string email, Action? onDispatch = null)
        where TUser : class
    {
        var user = await users.FindByEmailAsync(email);
        return user == null ? default : await DeliverCodeForUserAsync(context, users, sender, user, onDispatch);
    }

    internal static async Task<DeliveryResult> DeliverCodeForUserAsync<TUser>(
        HttpContext context, UserManager<TUser> users, IEmailSender<TUser> sender, TUser user, Action? onDispatch = null)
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
        var code = IdentityApiHelper.EncodeToken(token);
        context.RequestAborted.ThrowIfCancellationRequested();
        try
        {
            onDispatch?.Invoke();
            await IdentityEmailDelivery.SendAsync(context, () => sender.SendPasswordResetCodeAsync(user, recipient, code));
            await users.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "dispatched", "password_reset_dispatched", LogLevel.Information, context);
            return new(true);
        }
        catch (SmtpDeliveryException ex)
        {
            await users.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed", "password_reset_dispatch_failed", LogLevel.Warning, context);
            return new(false, ex.GetDeliveryWarning(AuthAuditLogging.TryGetScopedLog(context)));
        }
    }

    private static void RecordDeliveryWarning(HttpContext context, IdentityEmailDeliveryWarning? warning)
    {
        if (warning is not { } deliveryWarning) return;
        try { AuthAuditLogging.TryGetScopedLog(context)?.AddWarning(deliveryWarning.GetMessage(isRecovery: true)); }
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
                Code = PasswordTooLongCode,
                Description = PasswordTooLongMessage
            }));
        var user = await users.FindByEmailAsync(email);
        if (user == null || !await users.IsEmailConfirmedAsync(user))
            return await FailAsync(user);

        var token = IdentityApiHelper.DecodeToken(resetCode);
        if (token == null) return await FailAsync(user);

        var result = await users.ResetPasswordAsync(user, token, newPassword);
        if (!result.Succeeded)
            return await FailAsync(user, result);

        await users.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "completed", "password_reset_completed", LogLevel.Information, httpContext);
        return result;

        async Task<IdentityResult> FailAsync(TUser? target, IdentityResult? failure = null)
        {
            await users.LogIdentityEventAsync(target, HostingLogEvents.IdentityRecovery, "failed", "password_reset_failed", LogLevel.Warning, httpContext);
            return failure ?? IdentityResult.Failed(users.ErrorDescriber.InvalidToken());
        }
    }
}
