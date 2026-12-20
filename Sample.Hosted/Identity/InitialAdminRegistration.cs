using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using DRN.Framework.Utils.Logging;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Settings;

namespace Sample.Hosted.Identity;

internal readonly record struct RegistrationResult(IdentityResult IdentityResult, bool QueueUnavailable = false)
{
    internal bool Succeeded => !QueueUnavailable && IdentityResult.Succeeded;
}

[Scoped<InitialAdminRegistration>]
public sealed class InitialAdminRegistration(IdentityConfig config, IUserAdminRepository admins, UserManager<SampleUser> users)
{
    internal const string Acknowledgement = "If setup instructions are available for this address, follow the link in your email to continue.";
    internal const string RegistrationAcknowledgement = "Check your inbox for account instructions. If you still need a confirmation link, you can request another.";

    internal async Task<bool> IsOpenAsync(CancellationToken cancellationToken) =>
        config.InitialSystemAdminEmail != null && !await admins.IsInitialSetupCompleteAsync(cancellationToken);

    internal async Task<bool> IsReservedAsync(string? email, CancellationToken cancellationToken) =>
        config.IsInitialAdminEmail(email) && !await admins.IsInitialSetupCompleteAsync(cancellationToken);

    internal async Task<RegistrationResult> RegisterAsync(HttpContext context, string email)
    {
        if (!IdentityApiHelper.IsValidAccountEmail(email, users.Options))
            return new(IdentityResult.Failed(users.ErrorDescriber.InvalidEmail(email)));

        using var reservation = IdentityEmailDelivery.ReserveRegistration(context);
        if (reservation.Admission == IdentityEmailAdmission.QueueUnavailable)
            return new(IdentityResult.Failed(), QueueUnavailable: true);
        if (reservation.Suppressed) return new(IdentityResult.Success);

        if (await TrySendInstructionsAsync(context, email))
            return new(IdentityResult.Success);

        var user = new SampleUser { UserName = email, Email = email };
        var created = await admins.CreateRegistrationAsync(user, context.RequestAborted);
        if (!created.Succeeded)
            return new(IdentityApiHelper.GetPublicRegistrationResult(created, users.ErrorDescriber, email));

        var recipient = await users.GetEmailAsync(user);
        if (string.IsNullOrEmpty(recipient))
            return new(IdentityResult.Failed(new IdentityError { Code = "MissingEmail", Description = "Users must have an email." }));
        QueueInstructions(context, recipient, passwordReset: false);
        return new(IdentityResult.Success);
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
                : IdentityEmailDelivery.QueueRegistrationInstructions<SampleUser>(context, email,
                    Get.Endpoint.User.Identity.RegisterController.ConfirmEmail);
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

    internal async Task<IdentityResult> ConfirmAccountEmailAsync(HttpContext context, SampleUser user, string code, string? changedEmail)
    {
        if (string.IsNullOrEmpty(changedEmail))
            return await ConfirmRegistrationAsync(user, code, context.RequestAborted);

        if (await IsReservedAsync(changedEmail, context.RequestAborted))
            return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());

        return await IdentityEmailConfirmation.ConfirmAccountEmailAsync(context, users, user, code, changedEmail);
    }

    internal async Task<IdentityResult> ConfirmRegistrationAsync(SampleUser user, string code, CancellationToken cancellationToken)
    {
        if (await users.GetEmailAsync(user) == null)
            return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());

        return await admins.ConfirmRegistrationAsync(user, code, cancellationToken);
    }
}
