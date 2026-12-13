using Microsoft.AspNetCore.Identity;

namespace DRN.Framework.Utils.Auth;

/// <summary>
/// A scoped Identity store shared with the user manager. Setters stage changes until a single
/// UpdateAsync commits the account and its tokens together with optimistic concurrency checks.
/// </summary>
public interface IStagedIdentityStore<TUser> : IUserEmailStore<TUser>, IUserAuthenticatorKeyStore<TUser>,
    IUserTwoFactorRecoveryCodeStore<TUser> where TUser : class
{
    /// <summary>Discard an unsuccessful account and factor write before the scope can persist other changes.</summary>
    void DiscardChanges(TUser user);
}

internal static class StagedIdentityStoreExtensions
{
    // Identity can reject a staged change during validation, before the store receives UpdateAsync.
    internal static async Task<IdentityResult> ApplyStagedAsync<TUser>(this IStagedIdentityStore<TUser> store,
        TUser user, Func<Task<IdentityResult>> update) where TUser : class
    {
        IdentityResult? result = null;
        try
        {
            result = await update();
            return result;
        }
        finally
        {
            if (result?.Succeeded != true) store.DiscardChanges(user);
        }
    }
}
