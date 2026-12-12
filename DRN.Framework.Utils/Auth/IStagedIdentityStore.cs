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
