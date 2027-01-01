using System.Security.Claims;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal sealed class InvalidIdentityPrincipalException(string message) : System.Security.SecurityException(message);

/// <summary>The sign-in attempt could not be completed because verification or provisioning was unavailable.</summary>
public sealed class UnavailableSignInResult : SignInResult
{
    public static UnavailableSignInResult Instance { get; } = new();
    internal static UnavailableSignInResult AfterPasswordVerification { get; } = new();
    private UnavailableSignInResult() { }
    public override string ToString() => "Unavailable";
}

/// <summary>Identity sign-in integration for configured claims, unified audit logging, and original-evidence refresh.</summary>
public partial class DrnSignInManager<TUser>(UserManager<TUser> userManager, IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<TUser> claimsFactory, IOptions<IdentityOptions> optionsAccessor,
    ILogger<DrnSignInManager<TUser>> logger, IAuthenticationSchemeProvider schemes, IUserConfirmation<TUser> confirmation,
    AuthenticationClaimConfig claims)
    : SignInManager<TUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
    where TUser : class
{
    internal AuthenticationClaimConfig ClaimConfig => claims;
    private IAuthenticationSchemeProvider SchemeProvider { get; } = schemes;

    protected DrnSignInManager(DrnSignInManagerServices<TUser> services, ILogger<DrnSignInManager<TUser>> logger)
        : this(services.Users, services.Accessor, services.ClaimsFactory, services.Options, logger, services.Schemes, services.Confirmation, services.Claims) { }

    private readonly AsyncLocal<ClaimsPrincipal?> _refreshPrincipal = new();
    private readonly AsyncLocal<TUser?> _passwordChallengeUser = new();
    private readonly AsyncLocal<TUser?> _partialPasswordCheck = new();
    private readonly AsyncLocal<PendingTwoFactorSignIn?> _twoFactorAttempt = new();
    private readonly AsyncLocal<HttpContext?> _revocationContext = new();
    private PendingChallenge? _pendingChallenge;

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
            IdentityApiHelper.PerformMissingAccountCheck(Context, UserManager);
            await this.LogSignInFailureAsync(user: null, IdentityLoginDefaults.PrimaryFactorStage, "unknown_account");
            return SignInResult.Failed;
        }

        return await PasswordSignInAsync(user, password, isPersistent, lockoutOnFailure);
    }

    public override async Task<SignInResult> CheckPasswordSignInAsync(TUser user, string password, bool lockoutOnFailure)
    {
        ArgumentNullException.ThrowIfNull(user);
        var hasher = UserManager.PasswordHasher;
        var verification = new PasswordVerificationTracker(hasher);
        var result = await RunAttemptAsync(user, IdentityLoginDefaults.PrimaryFactorStage, async () =>
        {
            if (IsMfaEnforced) _partialPasswordCheck.Value = user;
            // Identity can throw during lockout persistence after the stored hash was already checked.
            UserManager.PasswordHasher = verification;
            try
            {
                return await base.CheckPasswordSignInAsync(user, password, lockoutOnFailure);
            }
            finally
            {
                UserManager.PasswordHasher = hasher;
                _partialPasswordCheck.Value = null;
            }
        });

        // Compute PBKDF2 outside the attempt lock so timing equalization never holds database row locks.
        if (!result.Succeeded && !verification.Performed)
            IdentityApiHelper.PerformMissingAccountCheck(Context, UserManager, user);
        return result;
    }

    private sealed class PasswordVerificationTracker(IPasswordHasher<TUser> inner) : IPasswordHasher<TUser>
    {
        internal bool Performed { get; private set; }

        public string HashPassword(TUser user, string password) => inner.HashPassword(user, password);

        public PasswordVerificationResult VerifyHashedPassword(TUser user, string hashedPassword, string providedPassword)
        {
            var result = inner.VerifyHashedPassword(user, hashedPassword, providedPassword);
            Performed = true;
            return result;
        }
    }

    // Identity normally resets after a valid password for an unenrolled user. Under global
    // MFA that password grants only setup access and must not replenish enrollment attempts.
    protected override Task ResetLockout(TUser user) =>
        ReferenceEquals(_partialPasswordCheck.Value, user) ? Task.CompletedTask : base.ResetLockout(user);

    protected override async Task<SignInResult> SignInOrTwoFactorAsync(TUser user, bool isPersistent,
        string? loginProvider = null, bool bypassTwoFactor = false)
    {
        var passwordSignIn = loginProvider == null && !bypassTwoFactor;
        var enforcePasswordChallenge = passwordSignIn && IsMfaEnforced;
        if (enforcePasswordChallenge)
        {
            bool available;
            try
            {
                available = await IsTwoFactorEnabledAsync(user);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && AttemptStore != null)
            {
                return await VerificationUnavailableAsync(user, IdentityLoginDefaults.PrimaryFactorStage, passwordVerified: true);
            }
            if (!available)
            {
                await this.LogSignInFailureAsync(user, IdentityLoginDefaults.PrimaryFactorStage, "not_allowed");
                return SignInResult.NotAllowed;
            }

            // Keep Identity on its challenge path even if provider availability changes before it issues the ticket.
            _passwordChallengeUser.Value = user;
        }
        else if (passwordSignIn && AuthenticationScheme == IdentityConstants.BearerScheme &&
                 await PrepareOptionalEnrollmentAsync(user) is { } failure)
            return failure;

        try
        {
            var result = await base.SignInOrTwoFactorAsync(user, isPersistent, loginProvider, bypassTwoFactor);
            _pendingChallenge = result.RequiresTwoFactor ? new PendingChallenge(user, loginProvider) : null;
            return result;
        }
        finally
        {
            if (enforcePasswordChallenge)
                _passwordChallengeUser.Value = null;
        }
    }

    private async Task<SignInResult?> PrepareOptionalEnrollmentAsync(TUser user)
    {
        if (!UserManager.SupportsUserSecurityStamp || !UserManager.SupportsUserTwoFactor ||
            !UserManager.SupportsUserAuthenticatorKey)
            return null;

        try
        {
            if (await UserManager.GetTwoFactorEnabledAsync(user)) return null;
            // Creating the first key rotates the stamp. A bearer ticket cannot be renewed in place.
            var provision = await IdentityAuthenticatorSetup.GetOrCreateKeyAsync(Context, this, user, issuingBearer: true);
            if (provision.Result.Succeeded) return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A failed store lookup must also stop token issuance.
        }
        return await VerificationUnavailableAsync(user, IdentityLoginDefaults.PrimaryFactorStage, passwordVerified: true);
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

    /// <summary>True while a forced sign-out owns the local cleanup and audit.</summary>
    protected bool IsForcedSignOut => _revocationContext.Value != null;

    public override async Task SignOutAsync()
    {
        var principal = Context.User;
        var revocation = _revocationContext.Value;
        if (revocation != null && IdentityMfaPolicy.RequiresLocalSignOut(Context, AuthenticationScheme))
            await IdentityMfaPolicy.SignOutCookiesLocallyAsync(Context);
        else
            await base.SignOutAsync();
        ClearPrincipal(Context);
        if (revocation != null && !ReferenceEquals(revocation, Context))
            ClearPrincipal(revocation);
        if (revocation == null && principal.Identity?.IsAuthenticated == true)
            this.LogIdentityEvent(principal, HostingLogEvents.IdentityRevocation, "completed", "sign_out");
    }

    /// <summary>Signs out the current session and emits a single correlated <see cref="HostingLogEvents.IdentityRevocation"/> audit event.</summary>
    public virtual async Task SignOutAsync(TUser user, string outcome, string reason,
        LogLevel level = LogLevel.Warning, HttpContext? httpContext = null)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(outcome);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        await SignOutWithoutAuditAsync(httpContext);
        await this.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, outcome, reason, level, httpContext);
    }

    /// <summary>Signs out the current session and emits a single correlated <see cref="HostingLogEvents.IdentityRevocation"/> audit event for a principal.</summary>
    public virtual async Task SignOutAsync(ClaimsPrincipal? principal, string outcome, string reason,
        LogLevel level = LogLevel.Warning, HttpContext? httpContext = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outcome);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var target = principal ?? (httpContext ?? Context).User;
        await SignOutWithoutAuditAsync(httpContext);
        this.LogIdentityEvent(target, HostingLogEvents.IdentityRevocation, outcome, reason, level, httpContext);
    }

    internal async Task SignOutWithoutAuditAsync(HttpContext? httpContext = null)
    {
        if (IsForcedSignOut) throw new InvalidOperationException("A forced sign-out is already in progress.");
        _revocationContext.Value = httpContext ?? Context;
        try
        {
            // Invoke the host's virtual hook. The revocation caller owns the single audit.
            await SignOutAsync();
        }
        finally
        {
            _revocationContext.Value = null;
        }
    }

    internal static void ClearPrincipal(HttpContext context)
    {
        context.User = new ClaimsPrincipal(new ClaimsIdentity());
        SynchronizeScopedUser(context);
    }

    private static void SynchronizeScopedUser(HttpContext context)
    {
        if (context.RequestServices?.GetService<IScopedUser>() is ScopedUser scopedUser)
            scopedUser.SetUser(context.User);
    }
}
