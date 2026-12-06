// This file is licensed to you under the MIT license.

using System.Security.Claims;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity.Controllers;

internal static class IdentityLoginDefaults
{
    public const string InvalidLoginMessage = "Invalid email or password.";
    public static readonly TimeSpan MfaSetupCredentialLifetime = TimeSpan.FromMinutes(5);
}

[ApiController]
[AllowAnonymous]
public abstract class IdentityLoginControllerBase<TUser> : ControllerBase where TUser : IdentityUser
{
    private readonly SignInManager<TUser> _signInManager;
    private readonly TimeProvider _timeProvider;
    private readonly IOptionsMonitor<BearerTokenOptions> _bearerTokenOptions;
    private readonly IOptions<AuthorizationOptions> _authorizationOptions;
    private readonly AuthenticationClaimConfig _claimConfig;

    protected IdentityLoginControllerBase()
    {
        var sp = ScopeContext.Services;
        _signInManager = sp.GetRequiredService<SignInManager<TUser>>();
        _timeProvider = sp.GetRequiredService<TimeProvider>();
        _bearerTokenOptions = sp.GetRequiredService<IOptionsMonitor<BearerTokenOptions>>();
        _authorizationOptions = sp.GetRequiredService<IOptions<AuthorizationOptions>>();
        _claimConfig = sp.GetService<AuthenticationClaimConfig>() ?? AuthenticationClaimConfig.Default;
    }

    [HttpPost(nameof(Login))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(AccessTokenResponse), StatusCodes.Status200OK)]
    public virtual async Task<IResult> Login([FromBody] LoginRequest login, [FromQuery] bool? useCookies, [FromQuery] bool? useSessionCookies)
    {
        var useCookieScheme = useCookies == true || useSessionCookies == true;
        var isPersistent = useCookies == true && useSessionCookies != true;
        _signInManager.AuthenticationScheme = useCookieScheme ? IdentityConstants.ApplicationScheme : IdentityConstants.BearerScheme;

        var isMfaEnforced = MfaAuthorization.IsMfaEnforced(_authorizationOptions.Value);
        TUser? user = null;
        if (isMfaEnforced)
        {
            user = await _signInManager.UserManager.FindByEmailAsync(login.Email);
            if (user == null)
                return TypedResults.Problem(IdentityLoginDefaults.InvalidLoginMessage, statusCode: StatusCodes.Status401Unauthorized);

            var isTwoFactorEnabled = await _signInManager.UserManager.GetTwoFactorEnabledAsync(user);
            if (!isTwoFactorEnabled)
                return await SignInForMfaSetupAsync(user, login.Password, useCookieScheme);
        }

        var result = user != null
            ? await _signInManager.PasswordSignInAsync(user, login.Password, isPersistent, lockoutOnFailure: true)
            : await _signInManager.PasswordSignInAsync(login.Email, login.Password, isPersistent, lockoutOnFailure: true);
        if (result.RequiresTwoFactor)
        {
            if (!string.IsNullOrEmpty(login.TwoFactorCode))
                result = await _signInManager.TwoFactorAuthenticatorSignInAsync(login.TwoFactorCode, isPersistent, rememberClient: !isMfaEnforced && isPersistent);
            else if (!string.IsNullOrEmpty(login.TwoFactorRecoveryCode))
                result = await _signInManager.TwoFactorRecoveryCodeSignInAsync(login.TwoFactorRecoveryCode);
        }

        if (!result.Succeeded)
            return TypedResults.Problem(IdentityLoginDefaults.InvalidLoginMessage, statusCode: StatusCodes.Status401Unauthorized);

        // The signInManager already produced the needed response in the form of a cookie or bearer token.
        return TypedResults.Empty;
    }

    private async Task<IResult> SignInForMfaSetupAsync(TUser user, string password, bool useCookieScheme)
    {
        var passwordCheck = await _signInManager.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        if (!passwordCheck.Succeeded)
            return TypedResults.Problem(IdentityLoginDefaults.InvalidLoginMessage, statusCode: StatusCodes.Status401Unauthorized);

        var expiresUtc = _timeProvider.GetUtcNow().Add(IdentityLoginDefaults.MfaSetupCredentialLifetime);
        return useCookieScheme
            ? await IssueSetupCookieAsync(user, expiresUtc)
            : await IssueSetupBearerTokenAsync(user, expiresUtc);
    }

    private async Task<IResult> IssueSetupCookieAsync(TUser user, DateTimeOffset expiresUtc)
    {
        await _signInManager.SignInAsync(user, new AuthenticationProperties
        {
            AllowRefresh = false,
            ExpiresUtc = expiresUtc,
            IsPersistent = false
        }, MfaClaimValues.MfaSetupRequired);

        return TypedResults.Empty;
    }

    private async Task<IResult> IssueSetupBearerTokenAsync(TUser user, DateTimeOffset expiresUtc)
    {
        var principal = await _signInManager.CreateUserPrincipalAsync(user);
        if (principal.Identity is not ClaimsIdentity identity)
            throw new InvalidOperationException("The user principal must contain a claims identity.");

        identity.AddClaim(new Claim(ClaimConventions.AuthenticationMethod, MfaClaimValues.MfaSetupRequired));
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties
        {
            AllowRefresh = false,
            ExpiresUtc = expiresUtc
        }, $"{IdentityConstants.BearerScheme}:AccessToken");
        var protector = _bearerTokenOptions.Get(IdentityConstants.BearerScheme).BearerTokenProtector;

        return TypedResults.Ok(new AccessTokenResponse
        {
            AccessToken = protector.Protect(ticket),
            ExpiresIn = (long)IdentityLoginDefaults.MfaSetupCredentialLifetime.TotalSeconds,
            RefreshToken = string.Empty
        });
    }

    [HttpPost(nameof(Refresh))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(AccessTokenResponse), StatusCodes.Status200OK)]
    public virtual async Task<IResult> Refresh([FromBody] RefreshRequest refreshRequest)
    {
        var refreshTokenProtector = _bearerTokenOptions.Get(IdentityConstants.BearerScheme).RefreshTokenProtector;
        var refreshTicket = refreshTokenProtector.Unprotect(refreshRequest.RefreshToken);

        // MFA-02: Stamp changes reject the next refresh; existing access tokens expire independently.
        // Cookie interval and recovery-operation boundaries are documented/tested in MfaRevocationTests.
        // Reject the /refresh attempt with a 401 if the token expired or the security stamp validation fails
        if (refreshTicket?.Properties.ExpiresUtc is not { } expiresUtc ||
            _timeProvider.GetUtcNow() >= expiresUtc ||
            !MfaPrincipal.HasSingleAccount(refreshTicket.Principal, _claimConfig, requireSubject: true) ||
            MfaPrincipal.IsRestricted(refreshTicket.Principal) ||
            await _signInManager.ValidateSecurityStampAsync(refreshTicket.Principal) is not { } user)
            return TypedResults.Challenge();

        // Apply the same email, phone and account confirmation rules as sign-in.
        if (!await _signInManager.CanSignInAsync(user) ||
            !await ConfirmedEmailAuthentication.IsTicketCurrentAsync(HttpContext.RequestServices, user, refreshTicket.Principal))
            return TypedResults.Challenge();

        var newPrincipal = await _signInManager.CreateUserPrincipalAsync(user);
        // Existing auth_time is preserved without renewal-time promotion. Verified MFA time/assurance
        // checks are opt-in through MfaPrincipal; provider evidence issuance remains MFA-07.
        if (!MfaClaimPreservation.Preserve(refreshTicket.Principal, newPrincipal, _claimConfig))
            return TypedResults.Challenge();

        return TypedResults.SignIn(newPrincipal, authenticationScheme: IdentityConstants.BearerScheme);
    }
}
