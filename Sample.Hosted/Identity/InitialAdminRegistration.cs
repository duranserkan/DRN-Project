using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Settings;

namespace Sample.Hosted.Identity;

[Scoped<InitialAdminRegistration>]
public sealed class InitialAdminRegistration(IdentityConfig config, IUserAdminRepository admins, UserManager<SampleUser> users,
    IIdentityConfirmationService confirmation, IEmailSender<SampleUser> sender)
{
    internal const string Acknowledgement = "If setup instructions are available for this address, check your inbox. Enter any emailed reset code under Forgot password.";

    internal async Task<bool> IsOpenAsync() =>
        config.InitialSystemAdminEmail != null && !await admins.IsInitialSetupCompleteAsync();

    private async Task<bool> IsReservedAsync(string? email) =>
        config.IsInitialAdminEmail(email) && !await admins.IsInitialSetupCompleteAsync();

    internal async Task<bool> TrySendInstructionsAsync(HttpContext context, string email)
    {
        if (config.InitialSystemAdminEmail is not { } configuredEmail || !config.IsInitialAdminEmail(email)) return false;

        try
        {
            var user = await admins.GetOrCreateInitialUserAsync(configuredEmail);
            if (user == null) return false;
            var storedAddress = await users.GetEmailAsync(user);
            if (storedAddress == null || !config.IsInitialAdminEmail(storedAddress)) return true;

            if (await users.IsEmailConfirmedAsync(user))
                await IdentityPasswordRecovery.SendCodeAsync(context, users, sender, storedAddress);
            else
                await confirmation.SendConfirmationEmailAsync(user, users, context, Get.Endpoint.User.Identity.RegisterController.ConfirmEmail, storedAddress);
        }
        catch (Exception) when (!context.RequestAborted.IsCancellationRequested)
        {
            ScopeContext.Log.AddWarning("Initial administrator instructions could not be sent.");
        }
        return true;
    }

    internal async Task<IdentityResult?> TryConfirmAsync(HttpContext context, SampleUser user, string code, string? changedEmail)
    {
        // An existing account must not carry previously chosen credentials onto the reserved address.
        var changingEmail = !string.IsNullOrEmpty(changedEmail);
        if (changingEmail && await IsReservedAsync(changedEmail))
            return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());

        if (await users.IsEmailConfirmedAsync(user)) return null;
        var email = await users.GetEmailAsync(user);
        // The legacy setup could grant the role before confirmation and the migration preserves that existing membership.
        if (!await IsReservedAsync(email) && !await users.IsInRoleAsync(user, UserRoles.SystemAdmin)) return null;
        if (changingEmail || email == null) return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());
        var result = await admins.ConfirmInitialUserAsync(user, code);
        if (result.Succeeded)
            await IdentityPasswordRecovery.SendCodeAsync(context, users, sender, email);
        return result;
    }
}
