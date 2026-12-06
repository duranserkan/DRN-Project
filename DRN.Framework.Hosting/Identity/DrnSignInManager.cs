using System.Security.Claims;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Identity sign-in integration for configured claims and original-evidence refresh.</summary>
public class DrnSignInManager<TUser>(UserManager<TUser> userManager, IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<TUser> claimsFactory, IOptions<IdentityOptions> optionsAccessor,
    ILogger<DrnSignInManager<TUser>> logger, IAuthenticationSchemeProvider schemes, IUserConfirmation<TUser> confirmation,
    AuthenticationClaimConfig claims)
    : SignInManager<TUser>(userManager, contextAccessor, claimsFactory, optionsAccessor,
        new IdentityScopedLogger<SignInManager<TUser>>(logger, contextAccessor, "IdentitySignInEvents"), schemes, confirmation)
    where TUser : class
{
    protected DrnSignInManager(DrnSignInManagerServices<TUser> services, ILogger<DrnSignInManager<TUser>> logger)
        : this(services.Users, services.Accessor, services.ClaimsFactory, services.Options, logger, services.Schemes, services.Confirmation, services.Claims) { }

    private ClaimsPrincipal? _refreshPrincipal;
    private TUser? _passwordChallengeUser;
    private readonly AsyncLocal<PendingTwoFactorSignIn?> _twoFactorAttempt = new();

    private bool IsMfaEnforced => MfaAuthorization.IsMfaEnforced(
        Context.RequestServices.GetRequiredService<IOptions<AuthorizationOptions>>().Value);

    public override Task<bool> IsTwoFactorClientRememberedAsync(TUser user) =>
        IsMfaEnforced ? Task.FromResult(false) : base.IsTwoFactorClientRememberedAsync(user);

    public override Task RememberTwoFactorClientAsync(TUser user) =>
        IsMfaEnforced ? Task.CompletedTask : base.RememberTwoFactorClientAsync(user);

    protected override async Task<SignInResult> SignInOrTwoFactorAsync(TUser user, bool isPersistent,
        string? loginProvider = null, bool bypassTwoFactor = false)
    {
        if (loginProvider != null || bypassTwoFactor || !IsMfaEnforced)
            return await base.SignInOrTwoFactorAsync(user, isPersistent, loginProvider, bypassTwoFactor);

        if (!await IsTwoFactorEnabledAsync(user))
            return SignInResult.NotAllowed;

        // Keep Identity on its challenge path even if provider availability changes before it issues the ticket.
        _passwordChallengeUser = user;
        try
        {
            return await base.SignInOrTwoFactorAsync(user, isPersistent, loginProvider, bypassTwoFactor);
        }
        finally
        {
            _passwordChallengeUser = null;
        }
    }

    public override Task<bool> IsTwoFactorEnabledAsync(TUser user) =>
        _passwordChallengeUser != null && ReferenceEquals(_passwordChallengeUser, user)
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
        foreach (var identity in identities)
        {
            // Stored profile claims cannot establish a completed authentication ceremony.
            var storedMfaMarkers = identity.Claims.Where(claim =>
            {
                var matchesConfiguredMfaMarker = claim.Type == claims.Mfa.ClaimType && claim.Value == claims.Mfa.ClaimValue;
                var matchesIdentityMfaMarker = claim is { Type: AuthClaimTypes.AuthenticationMethods, Value: MfaClaimValues.Amr };
                return matchesConfiguredMfaMarker || matchesIdentityMfaMarker;
            }).ToArray();

            foreach (var claim in storedMfaMarkers)
                identity.RemoveClaim(claim);

            if (_refreshPrincipal == null) continue;

            var refreshEvidencePreserved = MfaClaimPreservation.Preserve(_refreshPrincipal, identity, claims);
            if (!refreshEvidencePreserved)
                throw new System.Security.SecurityException("Cannot refresh a different or ambiguous account.");
        }
        return new ClaimsPrincipal(identities);
    }

    public override Task<SignInResult> TwoFactorAuthenticatorSignInAsync(string code, bool isPersistent, bool rememberClient) =>
        CompleteTwoFactorSignInAsync(() => base.TwoFactorAuthenticatorSignInAsync(code, isPersistent, rememberClient));

    public override Task<SignInResult> TwoFactorSignInAsync(string provider, string code, bool isPersistent, bool rememberClient) =>
        CompleteTwoFactorSignInAsync(() => base.TwoFactorSignInAsync(provider, code, isPersistent, rememberClient));

    public override Task<SignInResult> TwoFactorRecoveryCodeSignInAsync(string recoveryCode) =>
        CompleteTwoFactorSignInAsync(() => base.TwoFactorRecoveryCodeSignInAsync(recoveryCode));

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
        if (_refreshPrincipal != null)
        {
            await base.SignInWithClaimsAsync(user, authenticationProperties, []);
            return;
        }

        var evidence = additionalClaims.ToList();
        var mfaMarkers = evidence.Where(claim => claim is { Type: AuthClaimTypes.AuthenticationMethods, Value: MfaClaimValues.Amr }).ToArray();

        if (claims.Mfa != MfaClaimConfig.AspNetIdentity)
        {
            foreach (var marker in mfaMarkers)
            {
                var mapped = new Claim(claims.Mfa.ClaimType, claims.Mfa.ClaimValue, marker.ValueType,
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

        _refreshPrincipal = principal.Clone();
        try
        {
            await base.RefreshSignInAsync(user);
        }
        finally
        {
            _refreshPrincipal = null;
        }
    }
}
