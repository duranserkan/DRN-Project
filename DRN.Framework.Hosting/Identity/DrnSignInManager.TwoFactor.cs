using System.Security.Claims;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity;

public partial class DrnSignInManager<TUser>
{
    private const string RecoveryCodeStage = "RecoveryCode";

    private readonly record struct PendingChallenge(TUser User, string? LoginProvider);

    private async Task<SignInResult> RunAttemptAsync(TUser user, string stage, Func<Task<SignInResult>> attempt,
        bool authenticator = false, Func<bool>? recoveryCodeRejected = null)
    {
        SignInResult result;
        var store = AttemptStore;
        if (authenticator && (store == null || !UserManager.SupportsUserLockout ||
            !DrnAuthenticatorTokenProvider<TUser>.IsConfigured(Options) ||
            UserManager.ServiceProvider.GetService<DrnAuthenticatorTokenProvider<TUser>>()?.UsesStore(store) != true))
            return await VerificationUnavailableAsync(user, stage);
        if (store != null)
        {
            // Only the transaction owner may publish a sign-in or a challenge.
            if (store.IsAttemptActive) return await VerificationUnavailableAsync(user, stage);
            try
            {
                result = await store.ExecuteAttemptAsync(user, attempt, Context.RequestAborted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return await VerificationUnavailableAsync(user, stage);
            }
        }
        else
            result = await attempt();

        if (recoveryCodeRejected?.Invoke() == true) return await RecordRecoveryFailureAsync(user, result.IsLockedOut);
        if (result.IsLockedOut && store != null) return await PublishLockoutAsync(user);
        // A nontransactional recovery store reports its own write failures.
        if (recoveryCodeRejected == null || result.IsNotAllowed)
            await this.LogSignInResultFailureAsync(user, stage, result);
        return result;
    }

    private async Task<SignInResult> VerificationUnavailableAsync(TUser user, string stage, bool passwordVerified = false)
    {
        // The in-memory failure count may reflect a write that just rolled back.
        await this.LogSignInFailureWithCountAsync(user, stage, "verification_unavailable", null);
        return passwordVerified ? UnavailableSignInResult.AfterPasswordVerification : UnavailableSignInResult.Instance;
    }

    public override Task<SignInResult> TwoFactorAuthenticatorSignInAsync(string code, bool isPersistent, bool rememberClient) =>
        VerifyPendingAsync(Options.Tokens.AuthenticatorTokenProvider, "Authenticator",
            () => base.TwoFactorAuthenticatorSignInAsync(code, isPersistent, rememberClient));

    public override Task<SignInResult> TwoFactorSignInAsync(string provider, string code, bool isPersistent, bool rememberClient) =>
        VerifyPendingAsync(provider, provider, () => base.TwoFactorSignInAsync(provider, code, isPersistent, rememberClient));

    private async Task<SignInResult> VerifyPendingAsync(string provider, string stage, Func<Task<SignInResult>> verify)
    {
        var user = await GetTwoFactorAuthenticationUserAsync();
        if (user == null)
        {
            await this.LogSignInFailureAsync(user: null, stage, "missing_two_factor_session");
            return SignInResult.Failed;
        }
        var authenticator = provider == Options.Tokens.AuthenticatorTokenProvider || provider == TokenOptions.DefaultAuthenticatorProvider;
        // Keep the challenge until verification commits.
        Task<SignInResult> VerifyAsync() => TwoFactorCookieServices.RunAsync(Context, verify, _twoFactorAttempt.Value!.SignOuts);
        var result = await CompleteTwoFactorSignInAsync(() => RunAttemptAsync(user, stage, VerifyAsync, authenticator: authenticator));
        if (result.Succeeded)
            await this.LogIdentityEventAsync(user, HostingLogEvents.IdentitySignInSucceeded, "completed",
                authenticator ? "authenticator_sign_in" : "second_factor_sign_in");
        return result;
    }

    public override async Task<SignInResult> TwoFactorRecoveryCodeSignInAsync(string recoveryCode)
    {
        ArgumentNullException.ThrowIfNull(recoveryCode);

        var user = await GetTwoFactorAuthenticationUserAsync();
        if (user == null)
        {
            await this.LogSignInFailureAsync(user: null, RecoveryCodeStage, "missing_two_factor_session");
            return SignInResult.Failed;
        }

        var invalidCode = false;
        async Task<SignInResult> VerifyAsync()
        {
            if (await PreSignInCheck(user) is { } error) return error;
            if (await TryRedeemRecoveryCodeAsync(user, recoveryCode) is { } redemption) return redemption;

            var lockedOut = false;
            if (UserManager.SupportsUserLockout && await UserManager.GetLockoutEnabledAsync(user))
            {
                var failed = await UserManager.AccessFailedAsync(user);
                if (!failed.Succeeded) return await RecoveryWriteFailedAsync(user);
                lockedOut = await UserManager.IsLockedOutAsync(user);
            }
            invalidCode = true;
            return lockedOut ? SignInResult.LockedOut : SignInResult.Failed;
        }

        var result = await CompleteTwoFactorSignInAsync(() =>
            RunAttemptAsync(user, RecoveryCodeStage, VerifyAsync, recoveryCodeRejected: () => invalidCode));
        if (result.Succeeded)
        {
            await this.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "redeemed", "recovery_code_redeemed", LogLevel.Warning);
            await this.LogIdentityEventAsync(user, HostingLogEvents.IdentitySignInSucceeded, "completed", "recovery_code_sign_in");
        }
        return result;
    }

    private async Task<SignInResult?> TryRedeemRecoveryCodeAsync(TUser user, string recoveryCode)
    {
        var normalizedCode = recoveryCode.Replace(" ", string.Empty);
        if (!UserManager.SupportsUserTwoFactorRecoveryCodes || string.IsNullOrWhiteSpace(normalizedCode))
            return null;

        var redemption = await UserManager.RedeemTwoFactorRecoveryCodeAsync(user, normalizedCode);
        if (redemption.Succeeded) return await CompleteRecoveryAsync(user);

        // Only an invalid code should count as a guess. Identity can also return an account update failure.
        if (IdentityApiHelper.IsSingleError(redemption, UserManager.ErrorDescriber.RecoveryCodeRedemptionFailed().Code))
            return null;
        return await RecoveryWriteFailedAsync(user);
    }

    private Task<SignInResult> RecoveryWriteFailedAsync(TUser user)
    {
        // A normal return commits the attempt, including any earlier recovery-code write.
        if (AttemptStore != null)
            throw new InvalidOperationException("Unable to persist the recovery sign-in attempt.");
        return VerificationUnavailableAsync(user, RecoveryCodeStage);
    }

    private async Task<SignInResult> CompleteRecoveryAsync(TUser user)
    {
        if (UserManager.SupportsUserLockout)
        {
            var resetLockout = await UserManager.ResetAccessFailedCountAsync(user);
            if (!resetLockout.Succeeded)
            {
                if (AttemptStore != null)
                    throw new InvalidOperationException("Unable to reset failed recovery sign-in attempts.");
                await this.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed",
                    "recovery_lockout_reset_failed", LogLevel.Warning);
                return UnavailableSignInResult.Instance;
            }
        }

        var loginProvider = (await GetPendingChallengeAsync(user))?.LoginProvider;
        var attempt = _twoFactorAttempt.Value!;
        List<Claim> additionalClaims = [new Claim(AuthClaimTypes.AuthenticationMethods, MfaClaimValues.Amr)];
        if (!string.IsNullOrEmpty(loginProvider))
        {
            additionalClaims.Add(new Claim(ClaimTypes.AuthenticationMethod, loginProvider));
            if (await SchemeProvider.GetSchemeAsync(IdentityConstants.ExternalScheme) != null)
                attempt.SignOuts.Add(() => Context.SignOutAsync(IdentityConstants.ExternalScheme));
        }

        if (await SchemeProvider.GetSchemeAsync(IdentityConstants.TwoFactorUserIdScheme) != null)
            attempt.SignOuts.Add(() => Context.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme));
        await SignInWithClaimsAsync(user, isPersistent: false, additionalClaims);
        return SignInResult.Success;
    }

    private async Task<SignInResult> RecordRecoveryFailureAsync(TUser user, bool lockedOut)
    {
        // Identity resets the stored count when the lockout threshold is reached.
        if (lockedOut)
            await this.LogSignInFailureWithCountAsync(user, RecoveryCodeStage, "invalid_credentials", Options.Lockout.MaxFailedAccessAttempts);
        else
            await this.LogSignInFailureAsync(user, RecoveryCodeStage, "invalid_credentials");
        await this.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed", "recovery_code_failed", LogLevel.Warning);
        return lockedOut ? await LockedOut(user) : SignInResult.Failed;
    }

    internal async Task<TUser?> GetPasswordChallengeUserAsync()
    {
        var user = await GetTwoFactorAuthenticationUserAsync();
        // Only a matching challenge without an external provider establishes password sign-in.
        return user != null && await GetPendingChallengeAsync(user) is { LoginProvider: null } ? user : null;
    }

    private async Task<PendingChallenge?> GetPendingChallengeAsync(TUser user)
    {
        if (_pendingChallenge is { } challenge)
            return ReferenceEquals(challenge.User, user) ? challenge : null;

        var principal = (await Context.AuthenticateAsync(IdentityConstants.TwoFactorUserIdScheme)).Principal;
        if (principal == null || principal.FindFirstValue(ClaimTypes.Name) != await UserManager.GetUserIdAsync(user))
            return null;
        return new PendingChallenge(user, principal.FindFirstValue(ClaimTypes.AuthenticationMethod));
    }

    // Identity invokes this callback inside verification. Defer the audit to the transaction owner.
    protected override Task<SignInResult> LockedOut(TUser user) =>
        AttemptStore?.IsAttemptActive == true ? Task.FromResult(SignInResult.LockedOut) : PublishLockoutAsync(user);

    private async Task<SignInResult> PublishLockoutAsync(TUser user)
    {
        await this.LogIdentityEventAsync(user, HostingLogEvents.IdentityAccountLockedOut, "locked_out", "account_locked_out", LogLevel.Warning);
        return await base.LockedOut(user);
    }

    private async Task<SignInResult> CompleteTwoFactorSignInAsync(Func<Task<SignInResult>> verify)
    {
        // Publish challenge cleanup and tickets only after the attempt owner reports success.
        var attempt = new PendingTwoFactorSignIn();
        _twoFactorAttempt.Value = attempt;
        SignInResult result;
        try
        {
            result = await verify();
        }
        finally
        {
            _twoFactorAttempt.Value = null;
        }

        if (result.Succeeded)
        {
            _pendingChallenge = null;
            await attempt.IssueAsync();
        }
        return result;
    }

    /// <summary>Called after Identity verifies a second factor and before it builds the sign-in principal.</summary>
    protected virtual Task OnTwoFactorSignInVerifiedAsync(TUser user) => Task.CompletedTask;

    private sealed class PendingTwoFactorSignIn
    {
        private Func<Task>? _issueTicket;
        internal List<Func<Task>> SignOuts { get; } = [];
        internal Func<Task>? RememberClient { get; set; }

        internal void Capture(Func<Task> issueTicket)
        {
            if (Interlocked.CompareExchange(ref _issueTicket, issueTicket, null) != null)
                throw new InvalidOperationException("Identity supplied multiple tickets for one two-factor sign-in.");
        }

        internal async Task IssueAsync()
        {
            var issue = _issueTicket ?? throw new InvalidOperationException("Identity did not supply a two-factor ticket.");
            foreach (var signOut in SignOuts) await signOut();
            if (RememberClient != null) await RememberClient();
            await issue();
        }
    }
}
