using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using DRN.Framework.Utils.Logging;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Settings;

namespace Sample.Hosted.Identity;

[Scoped<InitialAdminRegistration>]
public sealed class InitialAdminRegistration(IdentityConfig config, IUserAdminRepository admins, UserManager<SampleUser> users,
    IEmailSender<SampleUser> sender)
{
    internal const string Acknowledgement = "If setup instructions are available for this address, check your inbox. Enter any emailed reset code under Forgot password.";
    internal const string RegistrationAcknowledgement = "Check your inbox for account instructions. If you still need a confirmation link, you can request another.";

    internal async Task<bool> IsOpenAsync(CancellationToken cancellationToken) =>
        config.InitialSystemAdminEmail != null && !await admins.IsInitialSetupCompleteAsync(cancellationToken);

    internal async Task<bool> IsReservedAsync(string? email, CancellationToken cancellationToken) =>
        config.IsInitialAdminEmail(email) && !await admins.IsInitialSetupCompleteAsync(cancellationToken);

    internal async Task<IdentityResult> RegisterAsync(HttpContext context, string email, string password)
    {
        if (!IdentityApiHelper.IsValidEmail(email))
            return IdentityResult.Failed(users.ErrorDescriber.InvalidEmail(email));

        IdentityEmailDelivery.ReserveCallerAdmission(context);
        var user = new SampleUser { UserName = email, Email = email };
        if (await IsReservedAsync(email, context.RequestAborted))
        {
            var validation = await ValidatePasswordAsync(user, password);
            if (!validation.Succeeded) return validation;
            if (await TrySendInstructionsAsync(context, email)) return IdentityResult.Success;
        }

        var created = await admins.CreateRegistrationAsync(user, password, context.RequestAborted);
        if (!created.Succeeded)
        {
            var duplicate = created.Errors.Any() && created.Errors.All(error =>
                error.Code == nameof(IdentityErrorDescriber.DuplicateEmail) || error.Code == nameof(IdentityErrorDescriber.DuplicateUserName));
            return duplicate ? IdentityResult.Success : created;
        }

        var recipient = await users.GetEmailAsync(user);
        if (string.IsNullOrEmpty(recipient))
            return IdentityResult.Failed(new IdentityError { Code = "MissingEmail", Description = "Users must have an email." });
        QueueInstructions(context, recipient, passwordReset: false);
        return IdentityResult.Success;
    }

    private async Task<IdentityResult> ValidatePasswordAsync(SampleUser candidate, string password)
    {
        List<IdentityError>? errors = null;
        foreach (var validator in users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(users, candidate, password);
            if (result.Succeeded) continue;
            errors ??= [];
            errors.AddRange(result.Errors);
        }
        return errors == null ? IdentityResult.Success : IdentityResult.Failed([.. errors]);
    }

    internal async Task<bool> TrySendInstructionsAsync(HttpContext context, string email)
    {
        if (config.InitialSystemAdminEmail is not { } configuredEmail || !config.IsInitialAdminEmail(email)) return false;

        string? storedAddress;
        bool confirmed;
        try
        {
            var user = await admins.GetOrCreateInitialUserAsync(configuredEmail, context.RequestAborted);
            if (user == null) return false;
            storedAddress = await users.GetEmailAsync(user);
            if (storedAddress == null || !config.IsInitialAdminEmail(storedAddress)) return true;

            confirmed = await users.IsEmailConfirmedAsync(user);
        }
        catch (Exception) when (!context.RequestAborted.IsCancellationRequested)
        {
            RecordFailure(context, "AccountStore", "AccountAccessFailed");
            return true;
        }
        QueueInstructions(context, storedAddress, passwordReset: confirmed);
        return true;
    }

    private static void QueueInstructions(HttpContext context, string email, bool passwordReset)
    {
        try
        {
            var admission = passwordReset
                ? IdentityEmailDelivery.QueuePasswordResetCode<SampleUser>(context, email)
                : IdentityEmailDelivery.QueueRegistrationInstructions<SampleUser>(context, email, Get.Endpoint.User.Identity.RegisterController.ConfirmEmail);
            if (admission == IdentityEmailAdmission.Acknowledged) return;
        }
        catch (Exception) when (!context.RequestAborted.IsCancellationRequested)
        {
            RecordFailure(context, "QueueAdmission", "AdmissionFailed");
            return;
        }
        RecordFailure(context, "QueueAdmission", "AdmissionRejected");
    }

    private static void RecordFailure(HttpContext context, string stage, string error)
    {
        try
        {
            var log = context.Features.Get<IScopedLog>() ?? ScopeContext.Log;
            if (log == null) return;
            log.Add("RegistrationStage", stage);
            log.Add("RegistrationFailure", error);
            log.AddWarning("Registration instructions could not be sent.");
        }
        catch (Exception) { /* A diagnostic failure must preserve the public acknowledgement. */ }
    }

    internal async Task<IdentityResult?> TryConfirmAsync(HttpContext context, SampleUser user, string code, string? changedEmail)
    {
        // An existing account must not carry previously chosen credentials onto the reserved address.
        var changingEmail = !string.IsNullOrEmpty(changedEmail);
        if (changingEmail && await IsReservedAsync(changedEmail, context.RequestAborted))
            return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());

        if (await users.IsEmailConfirmedAsync(user)) return null;
        var email = await users.GetEmailAsync(user);
        // The legacy setup could grant the role before confirmation and the migration preserves that existing membership.
        if (!await IsReservedAsync(email, context.RequestAborted) && !await users.IsInRoleAsync(user, UserRoles.SystemAdmin)) return null;
        if (changingEmail || email == null) return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());
        var result = await admins.ConfirmInitialUserAsync(user, code, context.RequestAborted);
        if (result.Succeeded)
            await IdentityPasswordRecovery.SendCodeAsync(context, users, sender, email);
        return result;
    }
}
