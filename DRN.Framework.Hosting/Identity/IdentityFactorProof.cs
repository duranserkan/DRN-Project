using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity;

internal readonly record struct FactorAudit(EventId Id, string Outcome, string Reason, LogLevel Level);

internal enum FactorChange { Enroll, Verify, ReplaceRecoveryCodes, Remove, ResetSetup }
internal enum FactorChangeStatus { Rejected, Unavailable, WriteFailed, ReplacementFailed, Applied }

internal sealed class FactorChangeResult(FactorChangeStatus status)
{
    internal FactorChangeStatus Status { get; } = status;
    internal IdentityResult? Failure { get; init; }
    [Sensitive] internal string[]? RecoveryCodes { get; init; }
    [Sensitive] internal string? SharedKey { get; init; }
    internal int RecoveryCodesLeft { get; init; }
}

// Returning a failed IdentityResult normally would still commit any earlier writes.
internal sealed class FactorWriteException(IdentityResult failure)
    : InvalidOperationException("Unable to persist the factor change.")
{
    internal IdentityResult Failure { get; } = failure;
}

internal static class IdentityFactorProof
{
    internal static async Task<FactorChangeResult> ApplyAsync<TUser>(HttpContext http, SignInManager<TUser> manager,
        TUser user, string? code, FactorChange change, Func<UserManager<TUser>, TUser, Task<IdentityResult>>? remove = null)
        where TUser : class
    {
        var users = manager.UserManager;
        var owner = users.ServiceProvider.GetService<IUserStore<TUser>>();
        var store = owner as IIdentityAttemptStore<TUser>;
        var requiresProof = change != FactorChange.ResetSetup;
        var proof = code ?? string.Empty;
        if (requiresProof && proof.Length == 0) return await RejectAsync(FactorChangeStatus.Rejected);
        if (owner == null || !ReferenceEquals(owner, http.RequestServices.GetService<IUserStore<TUser>>()) || store?.IsAttemptActive == true)
            return await RejectAsync(FactorChangeStatus.Unavailable);
        if (requiresProof && (store == null || !DrnAuthenticatorTokenProvider<TUser>.IsConfigured(users.Options)))
            return await RejectAsync(FactorChangeStatus.Unavailable);

        List<FactorAudit> audits = [];
        FactorChangeResult result;
        try
        {
            result = store == null
                ? await VerifyAsync()
                : await store.ExecuteAttemptAsync(user, VerifyAsync, http.RequestAborted);
        }
        catch (FactorWriteException ex)
        {
            var reason = change switch
            {
                FactorChange.Enroll => "authenticator_enrollment_write_failed",
                FactorChange.ResetSetup => "authenticator_setup_reset_write_failed",
                _ => "authenticator_removal_write_failed"
            };
            await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged, "failed", reason, LogLevel.Warning, http);
            return new(FactorChangeStatus.WriteFailed) { Failure = ex.Failure };
        }
        catch (RecoveryCodeReplacementException)
        {
            await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed",
                "recovery_codes_generation_failed", LogLevel.Warning, http);
            return new(FactorChangeStatus.ReplacementFailed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await RejectAsync(FactorChangeStatus.Unavailable);
        }

        foreach (var audit in audits)
            await manager.LogIdentityEventAsync(user, audit.Id, audit.Outcome, audit.Reason, audit.Level, http);
        return result.Status == FactorChangeStatus.Applied ? result : await RejectAsync(result.Status);

        async Task<FactorChangeResult> VerifyAsync()
        {
            if (!requiresProof)
            {
                if (await users.GetTwoFactorEnabledAsync(user)) return new(FactorChangeStatus.Rejected);
                return await ApplyChangeAsync(users, user, change, remove, audits);
            }
            if (!await manager.CanSignInAsync(user)) return new(FactorChangeStatus.Rejected);
            if (!users.SupportsUserLockout || !await users.GetLockoutEnabledAsync(user))
                return new(FactorChangeStatus.Unavailable);
            if (await users.IsLockedOutAsync(user)) return new(FactorChangeStatus.Rejected);

            if (!await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, proof))
            {
                if (!(await users.AccessFailedAsync(user)).Succeeded)
                    throw new InvalidOperationException("Unable to record the failed authenticator attempt.");
                if (await users.IsLockedOutAsync(user))
                    audits.Add(new(HostingLogEvents.IdentityAccountLockedOut, "locked_out", "account_locked_out", LogLevel.Warning));
                return new(FactorChangeStatus.Rejected);
            }

            if (!(await users.ResetAccessFailedCountAsync(user)).Succeeded)
                throw new InvalidOperationException("Unable to reset failed authenticator attempts.");
            return await ApplyChangeAsync(users, user, change, remove, audits);
        }

        async Task<FactorChangeResult> RejectAsync(FactorChangeStatus status)
        {
            var reason = status == FactorChangeStatus.Unavailable ? "authenticator_verification_unavailable"
                : change == FactorChange.Enroll ? "setup_verification_failed" : "factor_verification_failed";
            await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged, "failed", reason, LogLevel.Warning, http);
            return new(status);
        }
    }

    private static async Task<FactorChangeResult> ApplyChangeAsync<TUser>(UserManager<TUser> users, TUser user,
        FactorChange change, Func<UserManager<TUser>, TUser, Task<IdentityResult>>? remove, List<FactorAudit> audits)
        where TUser : class
    {
        string? key = null;
        if (change is FactorChange.Remove or FactorChange.ResetSetup)
        {
            ArgumentNullException.ThrowIfNull(remove);
            var removed = await remove(users, user);
            if (!removed.Succeeded) throw new FactorWriteException(removed);
            if (await users.GetTwoFactorEnabledAsync(user))
                throw new InvalidOperationException("Factor removal left the authenticator enabled.");
            key = await users.GetAuthenticatorKeyAsync(user);
            if (string.IsNullOrEmpty(key))
                throw new InvalidOperationException("Factor removal must supply a replacement authenticator key.");
        }
        else if (change == FactorChange.Enroll)
        {
            var enabled = await users.SetTwoFactorEnabledAsync(user, true);
            if (!enabled.Succeeded) throw new FactorWriteException(enabled);
            audits.Add(new(HostingLogEvents.IdentityFactorChanged, "enabled", "authenticator_enabled", LogLevel.Information));
        }

        string[]? codes = null;
        var count = 0;
        if (users.SupportsUserTwoFactorRecoveryCodes)
        {
            if (change is FactorChange.Enroll or FactorChange.ReplaceRecoveryCodes)
                (codes, count) = await IdentityRecoveryCodes.IssueAsync(users, user, change == FactorChange.ReplaceRecoveryCodes, audits);
            else
                count = await users.CountRecoveryCodesAsync(user);
        }
        return new(FactorChangeStatus.Applied) { RecoveryCodes = codes, RecoveryCodesLeft = count, SharedKey = key };
    }
}
