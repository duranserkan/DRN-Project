using System.Security.Claims;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal sealed class InvalidIdentityPrincipalException(string message) : System.Security.SecurityException(message);

/// <summary>Identity sign-in integration for configured claims, unified audit logging, and original-evidence refresh.</summary>
public class DrnSignInManager<TUser>(UserManager<TUser> userManager, IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<TUser> claimsFactory, IOptions<IdentityOptions> optionsAccessor,
    ILogger<DrnSignInManager<TUser>> logger, IAuthenticationSchemeProvider schemes, IUserConfirmation<TUser> confirmation,
    AuthenticationClaimConfig claims)
    : SignInManager<TUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
    where TUser : class
{
    private const string RecoveryCodeStage = "RecoveryCode";

    protected DrnSignInManager(DrnSignInManagerServices<TUser> services, ILogger<DrnSignInManager<TUser>> logger)
        : this(services.Users, services.Accessor, services.ClaimsFactory, services.Options, logger, services.Schemes, services.Confirmation, services.Claims) { }

    private readonly AsyncLocal<ClaimsPrincipal?> _refreshPrincipal = new();
    private readonly AsyncLocal<TUser?> _passwordChallengeUser = new();
    private readonly AsyncLocal<TUser?> _partialPasswordCheck = new();
    private readonly AsyncLocal<PendingTwoFactorSignIn?> _twoFactorAttempt = new();
    private (TUser User, string? LoginProvider)? _pendingChallenge;

    internal static async Task<SignInResult> BeginInlineLoginAsync(HttpContext http, SignInManager<TUser> manager,
        TUser user, string password, bool persistent)
    {
        // Identity caches the pending user for this request. A browser challenge cookie is only for multi-request login.
        var services = http.RequestServices;
        http.RequestServices = new TwoFactorServices(services, null);
        try
        {
            return await manager.PasswordSignInAsync(user, password, persistent, lockoutOnFailure: true);
        }
        finally
        {
            http.RequestServices = services;
        }
    }

    private bool IsMfaEnforced => MfaAuthorization.IsMfaEnforced(
        Context.RequestServices.GetRequiredService<IOptions<AuthorizationOptions>>().Value);

    private IIdentityAttemptStore<TUser>? AttemptStore =>
        UserManager.ServiceProvider.GetService<IUserStore<TUser>>() as IIdentityAttemptStore<TUser>;

    public override Task<bool> IsTwoFactorClientRememberedAsync(TUser user) =>
        IsMfaEnforced ? Task.FromResult(false) : base.IsTwoFactorClientRememberedAsync(user);

    public override Task RememberTwoFactorClientAsync(TUser user)
    {
        if (IsMfaEnforced) return Task.CompletedTask;
        if (_twoFactorAttempt.Value is not { } attempt) return base.RememberTwoFactorClientAsync(user);
        attempt.RememberClient = () => base.RememberTwoFactorClientAsync(user);
        return Task.CompletedTask;
    }

    public override async Task<SignInResult> PasswordSignInAsync(string userName, string password, bool isPersistent, bool lockoutOnFailure)
    {
        var user = await UserManager.FindByNameAsync(userName);
        if (user == null)
        {
            IdentityApiHelper.PerformMissingAccountCheck(Context);
            await this.LogSignInFailureAsync(user: null, IdentityLoginDefaults.PrimaryFactorStage, "unknown_account");
            return SignInResult.Failed;
        }

        return await PasswordSignInAsync(user, password, isPersistent, lockoutOnFailure);
    }

    public override Task<SignInResult> CheckPasswordSignInAsync(TUser user, string password, bool lockoutOnFailure) =>
        RunAttemptAsync(user, IdentityLoginDefaults.PrimaryFactorStage, async () =>
        {
            if (IsMfaEnforced) _partialPasswordCheck.Value = user;
            try
            {
                return await base.CheckPasswordSignInAsync(user, password, lockoutOnFailure);
            }
            finally
            {
                _partialPasswordCheck.Value = null;
            }
        });

    // Identity normally resets after a valid password for an unenrolled user. Under global
    // MFA that password grants only setup access and must not replenish enrollment attempts.
    protected override Task ResetLockout(TUser user) =>
        ReferenceEquals(_partialPasswordCheck.Value, user) ? Task.CompletedTask : base.ResetLockout(user);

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

    private async Task<SignInResult> VerificationUnavailableAsync(TUser user, string stage)
    {
        // The in-memory failure count may reflect a write that just rolled back.
        await this.LogSignInFailureWithCountAsync(user, stage, "verification_unavailable", null);
        return SignInResult.Failed;
    }

    protected override async Task<SignInResult> SignInOrTwoFactorAsync(TUser user, bool isPersistent,
        string? loginProvider = null, bool bypassTwoFactor = false)
    {
        var enforcePasswordChallenge = loginProvider == null && !bypassTwoFactor && IsMfaEnforced;
        if (enforcePasswordChallenge)
        {
            bool available;
            try
            {
                available = await IsTwoFactorEnabledAsync(user);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && AttemptStore != null)
            {
                return await VerificationUnavailableAsync(user, IdentityLoginDefaults.PrimaryFactorStage);
            }
            if (!available)
            {
                await this.LogSignInFailureAsync(user, IdentityLoginDefaults.PrimaryFactorStage, "not_allowed");
                return SignInResult.NotAllowed;
            }

            // Keep Identity on its challenge path even if provider availability changes before it issues the ticket.
            _passwordChallengeUser.Value = user;
        }
        try
        {
            var result = await base.SignInOrTwoFactorAsync(user, isPersistent, loginProvider, bypassTwoFactor);
            _pendingChallenge = result.RequiresTwoFactor ? (user, loginProvider) : null;
            return result;
        }
        finally
        {
            if (enforcePasswordChallenge)
                _passwordChallengeUser.Value = null;
        }
    }

    public override Task<bool> IsTwoFactorEnabledAsync(TUser user)
    {
        if (_passwordChallengeUser.Value is { } challenged && ReferenceEquals(challenged, user))
            return Task.FromResult(true);

        // Identity checks MFA here only to decide whether to reset lockout. Under mandatory MFA
        // defer provider discovery to SignInOrTwoFactorAsync, after the password attempt commits.
        if (_partialPasswordCheck.Value is { } checking && ReferenceEquals(checking, user) && UserManager.SupportsUserTwoFactor)
            return UserManager.GetTwoFactorEnabledAsync(user);

        return base.IsTwoFactorEnabledAsync(user);
    }

    public override async Task<ClaimsPrincipal> CreateUserPrincipalAsync(TUser user)
    {
        var principal = await base.CreateUserPrincipalAsync(user);
        var hasUnambiguousAccount = MfaPrincipal.HasSingleAccount(principal, claims, requireSubject: true);
        var userId = await UserManager.GetUserIdAsync(user);
        if (!hasUnambiguousAccount || !principal.Identities.Any(identity => identity.IsAuthenticated &&
                identity.HasClaim(claim => claim.Type == Options.ClaimsIdentity.UserIdClaimType && claim.Value == userId)))
            throw new InvalidIdentityPrincipalException("The principal factory must identify the supplied Identity account.");

        var identities = principal.Identities.Where(identity => identity.IsAuthenticated)
            .Select(identity => identity.Clone()).ToArray();
        var refreshPrincipal = _refreshPrincipal.Value;
        foreach (var identity in identities)
        {
            if (refreshPrincipal == null)
                MfaClaimPreservation.RemoveCeremonyClaims(identity, claims.Mfa);
            else if (!MfaClaimPreservation.Preserve(refreshPrincipal, identity, claims))
                throw new System.Security.SecurityException("Cannot refresh a different or ambiguous account.");
        }
        return new ClaimsPrincipal(identities);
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
        // The verified hook and final ticket must run only after the attempt commits.
        var result = await CompleteTwoFactorSignInAsync(() => RunAttemptAsync(user, stage, VerifyAsync, authenticator: authenticator));
        if (result.Succeeded)
            await this.LogIdentityEventAsync(user, HostingLogEvents.IdentitySignInSucceeded, "completed",
                authenticator ? "authenticator_sign_in" : "second_factor_sign_in");
        return result;

        async Task<SignInResult> VerifyAsync()
        {
            // Identity's private completion method signs out through HttpContext before requesting the ticket.
            var http = Context;
            var services = http.RequestServices;
            http.RequestServices = new TwoFactorServices(services, _twoFactorAttempt.Value!);
            try
            {
                return await verify();
            }
            finally
            {
                http.RequestServices = services;
            }
        }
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
        if (redemption.Errors.ToArray() is [var rejection] &&
            rejection.Code == UserManager.ErrorDescriber.RecoveryCodeRedemptionFailed().Code)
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
                return SignInResult.Failed;
            }
        }

        var loginProvider = await GetRecoveryProviderAsync(user);
        var attempt = _twoFactorAttempt.Value!;
        List<Claim> additionalClaims = [new Claim(AuthClaimTypes.AuthenticationMethods, MfaClaimValues.Amr)];
        if (!string.IsNullOrEmpty(loginProvider))
        {
            additionalClaims.Add(new Claim(ClaimTypes.AuthenticationMethod, loginProvider));
            attempt.SignOuts.Add(() => Context.SignOutAsync(IdentityConstants.ExternalScheme));
        }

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

    private async Task<string?> GetRecoveryProviderAsync(TUser user)
    {
        if (_pendingChallenge is { } challenge)
        {
            return ReferenceEquals(challenge.User, user) ? challenge.LoginProvider : null;
        }

        var pending = await Context.AuthenticateAsync(IdentityConstants.TwoFactorUserIdScheme);
        if (pending is not { Succeeded: true, Principal: { } principal } ||
            principal.FindFirstValue(ClaimTypes.Name) != await UserManager.GetUserIdAsync(user))
            return null;
        return principal.FindFirstValue(ClaimTypes.AuthenticationMethod);
    }

    // Identity invokes this callback inside verification. Defer the audit to the transaction owner.
    protected override Task<SignInResult> LockedOut(TUser user) =>
        AttemptStore?.IsAttemptActive == true ? Task.FromResult(SignInResult.LockedOut) : PublishLockoutAsync(user);

    private async Task<SignInResult> PublishLockoutAsync(TUser user)
    {
        await this.LogIdentityEventAsync(user, HostingLogEvents.IdentityAccountLockedOut, "locked_out", "account_locked_out", LogLevel.Warning);
        return await base.LockedOut(user);
    }

    internal async Task<SignInResult> CompleteTwoFactorSignInAsync(Func<Task<SignInResult>> verify)
    {
        if (_twoFactorAttempt.Value != null)
            return await verify();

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

    private sealed class TwoFactorServices(IServiceProvider services, PendingTwoFactorSignIn? attempt)
        : IServiceProvider, IAuthenticationService
    {
        private IAuthenticationService Authentication => services.GetRequiredService<IAuthenticationService>();

        public object? GetService(Type serviceType) =>
            serviceType == typeof(IAuthenticationService) ? this : services.GetService(serviceType);

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            if (attempt == null || (scheme != IdentityConstants.TwoFactorUserIdScheme && scheme != IdentityConstants.ExternalScheme))
                return Authentication.SignOutAsync(context, scheme, properties);

            attempt.SignOuts.Add(() => Authentication.SignOutAsync(context, scheme, properties));
            return Task.CompletedTask;
        }

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Authentication.AuthenticateAsync(context, scheme);

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Authentication.ChallengeAsync(context, scheme, properties);

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Authentication.ForbidAsync(context, scheme, properties);

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
            attempt == null && scheme == IdentityConstants.TwoFactorUserIdScheme
                ? Task.CompletedTask
                : Authentication.SignInAsync(context, scheme, principal, properties);
    }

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
        var principal = Context.User;
        await base.SignOutAsync();
        ClearPrincipal(Context);
        if (principal.Identity?.IsAuthenticated == true)
            this.LogIdentityEvent(principal, HostingLogEvents.IdentityRevocation, "completed", "sign_out");
    }

    internal static void ClearPrincipal(HttpContext context)
    {
        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());
        context.User = anonymous;
        if (context.RequestServices?.GetService<IScopedUser>() is ScopedUser scopedUser)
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
        if (!hasUnambiguousAccount || MfaPrincipal.IsRestricted(principal) ||
            UserManager.GetUserId(principal) != await UserManager.GetUserIdAsync(user) ||
            await ValidateSecurityStampAsync(principal) is not { } currentUser ||
            await PreSignInCheck(currentUser) != null ||
            !await ConfirmedEmailAuthentication.IsTicketCurrentAsync(Context.RequestServices, currentUser, principal))
            return;

        _refreshPrincipal.Value = new ClaimsPrincipal(principal.Identities.Select(identity => identity.Clone()));
        try
        {
            await base.RefreshSignInAsync(currentUser);
        }
        finally
        {
            _refreshPrincipal.Value = null;
        }
    }
}
