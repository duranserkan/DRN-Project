using Microsoft.AspNetCore.Identity;

namespace DRN.Framework.Utils.Auth;

internal static class IdentityFactorTokens
{
    internal const string Provider = "DRN.Identity";
    internal const string Recovery = "AuthenticatorRecovery";
}

/// <summary>
/// Serializes an Identity decision and its writes against the current account and factor.
/// Nested verification for the same user joins the decision. Only the outer call commits.
/// Sign-in and factor management must own the outer call so tickets and audits follow commit.
/// </summary>
public interface IIdentityAttemptStore<TUser> : IUserAuthenticationTokenStore<TUser> where TUser : class
{
    /// <summary>True if the enclosing sign-in or management operation owns failure accounting.</summary>
    bool IsAttemptActive { get; }

    /// <summary>
    /// Reject stale account or factor state. Invoke the callback at most once.
    /// Roll back and propagate callback exceptions. Return from the outer call only after durable commit.
    /// </summary>
    Task<TResult> ExecuteAttemptAsync<TResult>(TUser user, Func<Task<TResult>> attempt, CancellationToken cancellationToken);
}
