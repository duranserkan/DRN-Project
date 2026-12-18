// This file is licensed to you under the MIT license.

using DRN.Framework.Hosting.Logging;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity.Services;

/// <summary>Mailbox verification shared by browser forms and registration controllers.</summary>
public static class IdentityEmailConfirmation
{
    internal readonly record struct Outcome<TUser>(bool Confirmed, bool IsAddressChange, TUser? User) where TUser : class;

    internal static async Task<Outcome<TUser>> ApplyAsync<TUser>(
        HttpContext context, SignInManager<TUser> signIn, string userId, string code, string? changedEmail,
        bool hasChangedEmail, Func<UserManager<TUser>, TUser, string, string?, Task<IdentityResult>> confirmAccount)
        where TUser : class
    {
        var users = signIn.UserManager;
        var changingEmail = !string.IsNullOrEmpty(changedEmail);
        var user = string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(code)
            ? null
            : await users.FindByIdAsync(userId);
        var confirmed = false;
        if (user != null && IdentityApiHelper.DecodeToken(code) is { } token &&
            changingEmail == await users.IsEmailConfirmedAsync(user))
        {
            var result = await confirmAccount(users, user, token, changedEmail);
            confirmed = result.Succeeded;
        }

        if (!confirmed)
        {
            changingEmail = changingEmail || hasChangedEmail;
            await signIn.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed",
                changingEmail ? "email_change_failed" : "email_confirmation_failed", LogLevel.Warning, context);
        }
        else if (changingEmail)
        {
            await signIn.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "completed",
                "email_changed", LogLevel.Information, context);
        }
        else
        {
            await SendInitialPasswordCodeAsync(context, signIn, user!);
        }

        return new(confirmed, changingEmail, user);
    }

    private static async Task SendInitialPasswordCodeAsync<TUser>(HttpContext context, SignInManager<TUser> signIn, TUser user)
        where TUser : class
    {
        try
        {
            var email = await signIn.UserManager.GetEmailAsync(user);
            var queue = context.RequestServices.GetRequiredService<RegistrationEmailQueue>();
            if (IdentityApiHelper.IsValidEmail(email) && queue.TryQueueInitialPasswordCode<TUser>(context, email))
                return;
        }
        catch (Exception) when (!context.RequestAborted.IsCancellationRequested)
        {
            // Confirmation is already committed. A fresh request through Forgot can retry delivery.
        }
        await signIn.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery,
            "failed", "password_reset_dispatch_failed", LogLevel.Warning, context);
    }

    /// <summary>Applies a decoded confirmation or change token using the default account policy.</summary>
    public static async Task<IdentityResult> ConfirmAccountEmailAsync<TUser>(
        HttpContext context, UserManager<TUser> users, TUser user, string code, string? changedEmail) where TUser : class
    {
        if (string.IsNullOrEmpty(changedEmail))
        {
            // Never activate a password chosen before mailbox ownership was established.
            if (await users.HasPasswordAsync(user))
                return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());
            return await users.ConfirmEmailAsync(user, code);
        }

        if (!IdentityApiHelper.IsValidAccountEmail(changedEmail, users.Options) ||
            context.RequestServices.GetRequiredService<IUserStore<TUser>>() is not IStagedIdentityStore<TUser> store)
            return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());

        // ChangeEmailAsync verifies the token, validates both identifiers and persists one update.
        return await store.ApplyStagedAsync(user, async () =>
        {
            await store.SetUserNameAsync(user, changedEmail, context.RequestAborted);
            context.RequestAborted.ThrowIfCancellationRequested();
            return await users.ChangeEmailAsync(user, changedEmail, code);
        });
    }
}
