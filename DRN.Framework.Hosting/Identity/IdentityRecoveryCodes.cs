using System.Data.Common;
using DRN.Framework.Hosting.Logging;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity;

internal sealed class RecoveryCodeReplacementException(Exception? cause = null)
    : InvalidOperationException("Unable to replace recovery codes.", cause);

internal static class IdentityRecoveryCodes
{
    private static bool CanContinueAfterRecoveryFailure(Exception error)
    {
        // A failed SQL statement can abort the entire transaction, even when a provider wraps the error.
        for (Exception? cause = error; cause != null; cause = cause.InnerException)
            if (cause is DbException or OperationCanceledException) return false;
        return true;
    }

    internal static async Task<(string[]? Codes, int Count)> IssueAsync<TUser>(
        UserManager<TUser> users, TUser user, bool regenerate, List<FactorAudit> audits) where TUser : class
    {
        if (!regenerate)
        {
            try
            {
                var count = await users.CountRecoveryCodesAsync(user);
                if (count != 0) return (null, count);
            }
            catch (Exception ex) when (CanContinueAfterRecoveryFailure(ex))
            {
                // Never replace codes when the store cannot confirm that none remain.
                audits.Add(new(HostingLogEvents.IdentityRecovery, "failed", "recovery_codes_count_failed", LogLevel.Warning));
                return (null, 0);
            }
        }

        var codes = await GenerateRecoveryCodesAsync(users, user, regenerate, audits);
        return (codes, codes?.Length ?? 0);
    }

    private static async Task<string[]?> GenerateRecoveryCodesAsync<TUser>(
        UserManager<TUser> users, TUser user, bool regenerate, List<FactorAudit> audits) where TUser : class
    {
        string[]? codes = null;
        try
        {
            codes = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10))?.ToArray();
        }
        catch (Exception ex) when (CanContinueAfterRecoveryFailure(ex))
        {
            // A store may throw after saving the replacement. Discarding tracked changes cannot undo that write.
            if (regenerate) throw new RecoveryCodeReplacementException(ex);
        }
        finally
        {
            if (codes is not { Length: > 0 } && users.ServiceProvider.GetService<IUserStore<TUser>>() is IStagedIdentityStore<TUser> store)
                store.DiscardChanges(user);
        }
        if (codes is { Length: > 0 })
        {
            audits.Add(new(HostingLogEvents.IdentityRecovery, "generated",
                regenerate ? "recovery_codes_regenerated" : "recovery_codes_generated", LogLevel.Information));
            return codes;
        }
        if (regenerate) throw new RecoveryCodeReplacementException();
        // Enrollment started with zero codes. Never commit a batch the caller could not receive.
        if (await users.CountRecoveryCodesAsync(user) != 0)
            throw new InvalidOperationException("Unable to confirm that initial recovery codes were discarded.");
        audits.Add(new(HostingLogEvents.IdentityRecovery, "failed", "recovery_codes_generation_failed", LogLevel.Warning));
        return null;
    }
}
