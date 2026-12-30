using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity;

internal readonly record struct FactorAudit(EventId Id, string Outcome, string Reason, LogLevel Level);

internal enum FactorChange { Enroll, Verify, ReplaceRecoveryCodes, Remove, ResetSetup, VerifyAdministrator }
internal enum FactorChangeStatus { Rejected, Unavailable, WriteFailed, ReplacementFailed, Applied }

internal sealed class FactorChangeResult(FactorChangeStatus status)
{
    internal FactorChangeStatus Status { get; } = status;
    internal IdentityResult? Failure { get; init; }
    [Sensitive] internal string[]? RecoveryCodes { get; init; }
    [Sensitive] internal string? SharedKey { get; init; }
    internal int RecoveryCodesLeft { get; init; }
    internal IReadOnlyList<FactorAudit> Audits { get; init; } = [];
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
        var proof = code ?? string.Empty;
        if (change != FactorChange.ResetSetup && proof.Length == 0) return await RejectAsync(FactorChangeStatus.Rejected);
        if (!CanStartAttempt(http, users, owner, store, change))
            return await RejectAsync(FactorChangeStatus.Unavailable);

        Task<FactorChangeResult> VerifyAsync() => VerifyAndApplyAsync(manager, user, proof, change, remove);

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

        if (result.Status == FactorChangeStatus.Applied)
            await NotifyChangeAsync(http, users, user, change, result);
        foreach (var audit in result.Audits)
            await manager.LogIdentityEventAsync(user, audit.Id, audit.Outcome, audit.Reason, audit.Level, http);
        return result.Status == FactorChangeStatus.Applied ? result : await RejectAsync(result.Status);

        async Task<FactorChangeResult> RejectAsync(FactorChangeStatus status)
        {
            var reason = (status, change) switch
            {
                (FactorChangeStatus.Unavailable, _) => "authenticator_verification_unavailable",
                (_, FactorChange.Enroll) => "setup_verification_failed",
                _ => "factor_verification_failed"
            };
            await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged, "failed", reason, LogLevel.Warning, http);
            return new(status);
        }
    }

    private static Task NotifyChangeAsync<TUser>(HttpContext http, UserManager<TUser> users, TUser user, FactorChange change,
        FactorChangeResult result) where TUser : class
    {
        var subject = change switch
        {
            FactorChange.Enroll => "Authenticator enabled",
            FactorChange.Remove => "Authenticator removed",
            FactorChange.ReplaceRecoveryCodes when result.RecoveryCodes is { Length: > 0 } => "Recovery codes replaced",
            _ => null
        };
        return subject == null ? Task.CompletedTask : RegistrationEmailQueue.NotifyFactorChangeAsync(http, users, user, subject);
    }

    private static async Task<FactorChangeResult> VerifyAndApplyAsync<TUser>(SignInManager<TUser> manager, TUser user,
        string proof, FactorChange change, Func<UserManager<TUser>, TUser, Task<IdentityResult>>? remove) where TUser : class
    {
        if (change == FactorChange.ResetSetup)
        {
            if (await manager.UserManager.GetTwoFactorEnabledAsync(user)) return new(FactorChangeStatus.Rejected);
        }
        else if (await VerifyProofAsync(manager, user, proof) is { } failure)
            return failure;

        // Only the management API needs the remaining recovery-code count after verification.
        if (change == FactorChange.VerifyAdministrator) return new(FactorChangeStatus.Applied);
        return await ApplyChangeAsync(manager.UserManager, user, change, remove);
    }

    private static bool CanStartAttempt<TUser>(HttpContext http, UserManager<TUser> users, IUserStore<TUser>? owner,
        IIdentityAttemptStore<TUser>? store, FactorChange change) where TUser : class
    {
        if (owner == null || !ReferenceEquals(owner, http.RequestServices.GetService<IUserStore<TUser>>()) || store?.IsAttemptActive == true)
            return false;
        return change == FactorChange.ResetSetup || (store != null && DrnAuthenticatorTokenProvider<TUser>.IsConfigured(users.Options));
    }

    private static async Task<FactorChangeResult?> VerifyProofAsync<TUser>(SignInManager<TUser> manager, TUser user,
        string proof) where TUser : class
    {
        var users = manager.UserManager;
        if (!await manager.CanSignInAsync(user)) return new(FactorChangeStatus.Rejected);
        if (!users.SupportsUserLockout || !await users.GetLockoutEnabledAsync(user))
            return new(FactorChangeStatus.Unavailable);
        if (await users.IsLockedOutAsync(user)) return new(FactorChangeStatus.Rejected);

        if (!await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, proof))
        {
            if (await RecordFailureAsync(users, user))
                return new(FactorChangeStatus.Rejected)
                {
                    Audits = [new(HostingLogEvents.IdentityAccountLockedOut, "locked_out", "account_locked_out", LogLevel.Warning)]
                };
            return new(FactorChangeStatus.Rejected);
        }

        if (!(await users.ResetAccessFailedCountAsync(user)).Succeeded)
            throw new InvalidOperationException("Unable to reset failed authenticator attempts.");
        return null;
    }

    internal static async Task<bool> RecordFailureAsync<TUser>(UserManager<TUser> users, TUser user) where TUser : class
    {
        if (!(await users.AccessFailedAsync(user)).Succeeded)
            throw new InvalidOperationException("Unable to record the failed authenticator attempt.");
        return await users.IsLockedOutAsync(user);
    }

    private static async Task<FactorChangeResult> ApplyChangeAsync<TUser>(UserManager<TUser> users, TUser user,
        FactorChange change, Func<UserManager<TUser>, TUser, Task<IdentityResult>>? remove)
        where TUser : class
    {
        List<FactorAudit> audits = [];
        string? key = null;
        if (change is FactorChange.Remove or FactorChange.ResetSetup)
        {
            ArgumentNullException.ThrowIfNull(remove);
            key = await RemoveFactorAsync(users, user, remove);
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
        return new(FactorChangeStatus.Applied) { RecoveryCodes = codes, RecoveryCodesLeft = count, SharedKey = key, Audits = audits };
    }

    private static async Task<string> RemoveFactorAsync<TUser>(UserManager<TUser> users, TUser user,
        Func<UserManager<TUser>, TUser, Task<IdentityResult>> remove) where TUser : class
    {
        var removed = await remove(users, user);
        if (!removed.Succeeded) throw new FactorWriteException(removed);
        if (await users.GetTwoFactorEnabledAsync(user))
            throw new InvalidOperationException("Factor removal left the authenticator enabled.");
        var key = await users.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
            throw new InvalidOperationException("Factor removal must supply a replacement authenticator key.");
        return key;
    }
}
