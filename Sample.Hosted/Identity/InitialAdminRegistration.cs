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
public sealed class InitialAdminRegistration(IdentityConfig config, IUserAdminRepository admins, UserManager<SampleUser> users,
    IEmailSender<SampleUser> sender)
{
    internal const string Acknowledgement = "If setup instructions are available for this address, check your inbox. Enter any emailed reset code under Forgot password.";
    internal const string RegistrationAcknowledgement = "Check your inbox for account instructions. If you still need a confirmation link, you can request another.";

    internal async Task<bool> IsOpenAsync(CancellationToken cancellationToken) =>
        config.InitialSystemAdminEmail != null && !await admins.IsInitialSetupCompleteAsync(cancellationToken);

    internal async Task<bool> IsReservedAsync(string? email, CancellationToken cancellationToken) =>
        config.IsInitialAdminEmail(email) && !await admins.IsInitialSetupCompleteAsync(cancellationToken);

    internal async Task<RegistrationResult> RegisterAsync(HttpContext context, string email)
    {
        if (!IdentityApiHelper.IsValidEmail(email))
            return new(IdentityResult.Failed(users.ErrorDescriber.InvalidEmail(email)));

        if (IdentityEmailDelivery.ReserveCallerAdmission(context) == IdentityEmailAdmission.QueueUnavailable)
            return new(IdentityResult.Failed(), QueueUnavailable: true);

        if (await IsReservedAsync(email, context.RequestAborted) && await TrySendInstructionsAsync(context, email))
            return new(IdentityResult.Success);

        var user = new SampleUser { UserName = email, Email = email };
        var created = await admins.CreateRegistrationAsync(user, context.RequestAborted);
        if (!created.Succeeded)
        {
            var duplicate = created.Errors.Any() && created.Errors.All(error =>
                error.Code == nameof(IdentityErrorDescriber.DuplicateEmail) || error.Code == nameof(IdentityErrorDescriber.DuplicateUserName));
            return new(duplicate ? IdentityResult.Success : created);
        }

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
        if (changingEmail || await users.GetEmailAsync(user) == null)
            return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());
        var result = await admins.ConfirmRegistrationAsync(user, code, context.RequestAborted);
        if (result.Succeeded)
        {
            try
            {
                await IdentityPasswordRecovery.SendCodeAsync(context, users, sender, user);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested ||
                context.RequestServices?.GetService<IHostApplicationLifetime>()?.ApplicationStopping.IsCancellationRequested == true)
            {
                // Email confirmation has already committed; do not turn a post-commit disconnect or host shutdown into a 500 failure.
                RecordFailure(context, "PasswordReset",
                    context.RequestAborted.IsCancellationRequested ? "ClientDisconnected" : "HostStopping");
            }
        }
        return result;
    }
}
