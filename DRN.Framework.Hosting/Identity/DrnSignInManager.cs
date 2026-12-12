using System.Security.Claims;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Identity sign-in integration for configured claims, unified audit logging, and original-evidence refresh.</summary>
public class DrnSignInManager<TUser>(UserManager<TUser> userManager, IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<TUser> claimsFactory, IOptions<IdentityOptions> optionsAccessor,
    ILogger<DrnSignInManager<TUser>> logger, IAuthenticationSchemeProvider schemes, IUserConfirmation<TUser> confirmation,
    AuthenticationClaimConfig claims)
    : SignInManager<TUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
    where TUser : class
{
    protected DrnSignInManager(DrnSignInManagerServices<TUser> services, ILogger<DrnSignInManager<TUser>> logger)
        : this(services.Users, services.Accessor, services.ClaimsFactory, services.Options, logger, services.Schemes, services.Confirmation, services.Claims) { }

    private readonly AsyncLocal<ClaimsPrincipal?> _refreshPrincipal = new();
    private readonly AsyncLocal<TUser?> _passwordChallengeUser = new();
    private readonly AsyncLocal<PendingTwoFactorSignIn?> _twoFactorAttempt = new();
    private string? _localTwoFactorChallengeUserId;

    private bool IsMfaEnforced => MfaAuthorization.IsMfaEnforced(
        Context.RequestServices.GetRequiredService<IOptions<AuthorizationOptions>>().Value);

    public override Task<bool> IsTwoFactorClientRememberedAsync(TUser user) =>
        IsMfaEnforced ? Task.FromResult(false) : base.IsTwoFactorClientRememberedAsync(user);

    public override Task RememberTwoFactorClientAsync(TUser user) =>
        IsMfaEnforced ? Task.CompletedTask : base.RememberTwoFactorClientAsync(user);

    public override async Task<SignInResult> PasswordSignInAsync(string userName, string password, bool isPersistent, bool lockoutOnFailure)
    {
        var user = await UserManager.FindByNameAsync(userName);
        if (user == null)
        {
            await this.LogSignInFailureAsync(user: null, "Password", "unknown_account");
            return SignInResult.Failed;
        }

        return await PasswordSignInAsync(user, password, isPersistent, lockoutOnFailure);
    }

    public override async Task<SignInResult> CheckPasswordSignInAsync(TUser user, string password, bool lockoutOnFailure)
    {
        var result = await base.CheckPasswordSignInAsync(user, password, lockoutOnFailure);
        if (!result.Succeeded && !result.IsLockedOut)
            await this.LogSignInResultFailureAsync(user, "Password", result);
        return result;
    }

    protected override async Task<SignInResult> SignInOrTwoFactorAsync(TUser user, bool isPersistent,
        string? loginProvider = null, bool bypassTwoFactor = false)
    {
        SignInResult result;
        if (loginProvider != null || bypassTwoFactor || !IsMfaEnforced)
        {
            result = await base.SignInOrTwoFactorAsync(user, isPersistent, loginProvider, bypassTwoFactor);
            _localTwoFactorChallengeUserId = result.RequiresTwoFactor && loginProvider == null
                ? await UserManager.GetUserIdAsync(user)
                : null;
            return result;
        }

        if (!await IsTwoFactorEnabledAsync(user))
        {
            await this.LogSignInFailureAsync(user, "Password", "not_allowed");
            return SignInResult.NotAllowed;
        }

        // Keep Identity on its challenge path even if provider availability changes before it issues the ticket.
        _passwordChallengeUser.Value = user;
        try
        {
            result = await base.SignInOrTwoFactorAsync(user, isPersistent, loginProvider, bypassTwoFactor);
            _localTwoFactorChallengeUserId = result.RequiresTwoFactor
                ? await UserManager.GetUserIdAsync(user)
                : null;
            return result;
        }
        finally
        {
            _passwordChallengeUser.Value = null;
        }
    }

    public override Task<bool> IsTwoFactorEnabledAsync(TUser user) =>
        _passwordChallengeUser.Value != null && ReferenceEquals(_passwordChallengeUser.Value, user)
            ? Task.FromResult(true)
            : base.IsTwoFactorEnabledAsync(user);

    public override async Task<ClaimsPrincipal> CreateUserPrincipalAsync(TUser user)
    {
        var principal = await base.CreateUserPrincipalAsync(user);
        var hasUnambiguousAccount = MfaPrincipal.HasSingleAccount(principal, claims, requireSubject: true);
        if (!hasUnambiguousAccount)
            throw new System.Security.SecurityException("The principal factory must identify one account.");

        var identities = principal.Identities.Where(identity => identity.IsAuthenticated)
            .Select(identity => identity.Clone()).ToArray();
        var refreshPrincipal = _refreshPrincipal.Value;
        foreach (var identity in identities)
        {
            // Stored profile claims cannot establish a completed authentication ceremony or fresh auth_time.
            MfaClaimPreservation.RemoveCeremonyClaims(identity, claims.Mfa);

            if (refreshPrincipal == null) continue;

            var refreshEvidencePreserved = MfaClaimPreservation.Preserve(refreshPrincipal, identity, claims);
            if (!refreshEvidencePreserved)
                throw new System.Security.SecurityException("Cannot refresh a different or ambiguous account.");
        }
        return new ClaimsPrincipal(identities);
    }

    public override async Task<SignInResult> TwoFactorAuthenticatorSignInAsync(string code, bool isPersistent, bool rememberClient)
    {
        var result = await CompleteTwoFactorSignInAsync(() => base.TwoFactorAuthenticatorSignInAsync(code, isPersistent, rememberClient));
        if (!result.Succeeded && !result.IsLockedOut)
        {
            var user = await GetTwoFactorAuthenticationUserAsync();
            await this.LogSignInResultFailureAsync(user, "Authenticator", result);
        }
        return result;
    }

    public override async Task<SignInResult> TwoFactorSignInAsync(string provider, string code, bool isPersistent, bool rememberClient)
    {
        var result = await CompleteTwoFactorSignInAsync(() => base.TwoFactorSignInAsync(provider, code, isPersistent, rememberClient));
        if (!result.Succeeded && !result.IsLockedOut)
        {
            var user = await GetTwoFactorAuthenticationUserAsync();
            await this.LogSignInResultFailureAsync(user, provider, result);
        }
        return result;
    }

    public override async Task<SignInResult> TwoFactorRecoveryCodeSignInAsync(string recoveryCode)
    {
        ArgumentNullException.ThrowIfNull(recoveryCode);

        var user = await GetTwoFactorAuthenticationUserAsync();
        if (user == null)
        {
            await this.LogSignInFailureAsync(user: null, "RecoveryCode", "missing_two_factor_session");
            return SignInResult.Failed;
        }

        if (await PreSignInCheck(user) is { } error)
        {
            if (!error.IsLockedOut)
                await this.LogSignInResultFailureAsync(user, "RecoveryCode", error);
            return error;
        }

        var normalizedCode = recoveryCode.Replace(" ", string.Empty);
        var redeemed = await UserManager.RedeemTwoFactorRecoveryCodeAsync(user, normalizedCode);
        if (!redeemed.Succeeded)
        {
            var lockedOut = false;
            var attemptCount = 0;
            if (UserManager.SupportsUserLockout && await UserManager.GetLockoutEnabledAsync(user))
            {
                var priorAttempts = await UserManager.GetAccessFailedCountAsync(user);
                var failed = await UserManager.AccessFailedAsync(user);
                if (failed.Succeeded)
                {
                    lockedOut = await UserManager.IsLockedOutAsync(user);
                    attemptCount = lockedOut
                        ? priorAttempts + 1
                        : await UserManager.GetAccessFailedCountAsync(user);
                }
            }

            await this.LogSignInFailureWithCountAsync(user, "RecoveryCode", "invalid_credentials", attemptCount);
            await this.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed", "recovery_code_failed", LogLevel.Warning);
            return lockedOut ? await LockedOut(user) : SignInResult.Failed;
        }

        if (UserManager.SupportsUserLockout)
        {
            var resetLockout = await UserManager.ResetAccessFailedCountAsync(user);
            if (!resetLockout.Succeeded)
            {
                await this.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed",
                    "recovery_lockout_reset_failed", LogLevel.Warning);
                return SignInResult.Failed;
            }
        }

        if (_twoFactorAttempt.Value == null)
            await OnTwoFactorSignInVerifiedAsync(user);

        var userId = await UserManager.GetUserIdAsync(user);
        var isSameRequestLocalChallenge = string.Equals(_localTwoFactorChallengeUserId, userId, StringComparison.Ordinal);
        _localTwoFactorChallengeUserId = null;

        string? loginProvider = null;
        if (!isSameRequestLocalChallenge)
        {
            var twoFactorAuth = await Context.AuthenticateAsync(IdentityConstants.TwoFactorUserIdScheme);
            if (twoFactorAuth?.Principal != null &&
                string.Equals(twoFactorAuth.Principal.FindFirstValue(ClaimTypes.Name), userId, StringComparison.Ordinal))
                loginProvider = twoFactorAuth.Principal.FindFirstValue(ClaimTypes.AuthenticationMethod);
        }

        List<Claim> additionalClaims = [new Claim(AuthClaimTypes.AuthenticationMethods, MfaClaimValues.Amr)];
        if (!string.IsNullOrEmpty(loginProvider))
        {
            additionalClaims.Add(new Claim(ClaimTypes.AuthenticationMethod, loginProvider));
            await Context.SignOutAsync(IdentityConstants.ExternalScheme);
        }

        await Context.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
        await SignInWithClaimsAsync(user, isPersistent: false, additionalClaims);
        await this.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "redeemed", "recovery_code_redeemed", LogLevel.Warning);
        return SignInResult.Success;
    }

    protected override async Task<SignInResult> LockedOut(TUser user)
    {
        await this.LogIdentityEventAsync(user, HostingLogEvents.IdentityAccountLockedOut, "locked_out", "account_locked_out", LogLevel.Warning);
        return await base.LockedOut(user);
    }

    internal async Task<SignInResult> CompleteTwoFactorSignInAsync(Func<Task<SignInResult>> verify)
    {
        if (_twoFactorAttempt.Value != null)
            return await verify();

        // Identity asks for a ticket inside its verifier. Defer that one write until the verifier returns success.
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
            await attempt.IssueAsync();
        return result;
    }

    private sealed class PendingTwoFactorSignIn
    {
        private Func<Task>? _issueTicket;

        internal void Capture(Func<Task> issueTicket)
        {
            if (Interlocked.CompareExchange(ref _issueTicket, issueTicket, null) != null)
                throw new InvalidOperationException("Identity supplied multiple tickets for one two-factor sign-in.");
        }

        internal Task IssueAsync() =>
            (_issueTicket ?? throw new InvalidOperationException("Identity did not supply a two-factor ticket."))();
    }

    public override async Task SignInWithClaimsAsync(TUser user, AuthenticationProperties? authenticationProperties,
        IEnumerable<Claim> additionalClaims)
    {
        if (_refreshPrincipal.Value != null)
        {
            await base.SignInWithClaimsAsync(user, authenticationProperties, []);
            return;
        }

        var evidence = additionalClaims.ToList();
        var mfaMarkers = evidence.Where(claim => claim is { Type: AuthClaimTypes.AuthenticationMethods, Value: MfaClaimValues.Amr }).ToArray();

        if (claims.Mfa != MfaClaimConfig.AspNetIdentity && claims.Mfa.IssuedClaimValue is { } issuedValue)
        {
            foreach (var marker in mfaMarkers)
            {
                if (claims.Mfa.Matches(marker) || !claims.Mfa.MatchesIssuer(marker.Issuer))
                    continue;

                var mapped = new Claim(claims.Mfa.ClaimType, issuedValue, marker.ValueType,
                    marker.Issuer, marker.OriginalIssuer);
                foreach (var property in marker.Properties)
                    mapped.Properties.Add(property.Key, property.Value);
                evidence.Add(mapped);
            }
        }

        if (mfaMarkers.Length > 0 && _twoFactorAttempt.Value is { } attempt)
        {
            attempt.Capture(async () =>
            {
                await OnTwoFactorSignInVerifiedAsync(user);
                await base.SignInWithClaimsAsync(user, authenticationProperties, evidence);
            });
            return;
        }

        await base.SignInWithClaimsAsync(user, authenticationProperties, evidence);
    }

    /// <summary>Called after Identity verifies a second factor and before it builds the sign-in principal.</summary>
    protected virtual Task OnTwoFactorSignInVerifiedAsync(TUser user) => Task.CompletedTask;

    public override async Task SignOutAsync()
    {
        await base.SignOutAsync();
        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());
        Context.User = anonymous;
        if (Context.RequestServices?.GetService<IScopedUser>() is ScopedUser scopedUser)
            scopedUser.SetUser(anonymous);
    }

    public override async Task RefreshSignInAsync(TUser user)
    {
        var result = await Context.AuthenticateAsync(AuthenticationScheme);
        var principal = result.Principal;
        if (!result.Succeeded || principal == null)
            return;

        var hasAuthenticatedIdentity = principal.Identity?.IsAuthenticated == true;
        if (!hasAuthenticatedIdentity)
            return;

        var hasUnambiguousAccount = MfaPrincipal.HasSingleAccount(principal, claims, requireSubject: true);
        if (!hasUnambiguousAccount)
            return;

        _refreshPrincipal.Value = principal.Clone();
        try
        {
            await base.RefreshSignInAsync(user);
        }
        finally
        {
            _refreshPrincipal.Value = null;
        }
    }
}
