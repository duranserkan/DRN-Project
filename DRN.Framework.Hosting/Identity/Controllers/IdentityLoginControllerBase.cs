// This file is licensed to you under the MIT license.

using System.Security.Claims;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity.Controllers;

internal static class IdentityLoginDefaults
{
    public const string InvalidLoginMessage = "Invalid email or password.";
    public const int MaxRecoveryCodeLength = 64;
    public static readonly TimeSpan MfaSetupCredentialLifetime = TimeSpan.FromMinutes(5);
}

[ApiController]
[AllowAnonymous]
public abstract class IdentityLoginControllerBase<TUser> : ControllerBase where TUser : class
{
    private SignInManager<TUser> SignInManager => HttpContext.RequestServices.GetRequiredService<SignInManager<TUser>>();
    private TimeProvider TimeProvider => HttpContext.RequestServices.GetRequiredService<TimeProvider>();
    private IOptionsMonitor<BearerTokenOptions> BearerTokenOptions => HttpContext.RequestServices.GetRequiredService<IOptionsMonitor<BearerTokenOptions>>();
    private IOptions<AuthorizationOptions> AuthorizationOptions => HttpContext.RequestServices.GetRequiredService<IOptions<AuthorizationOptions>>();
    private AuthenticationClaimConfig ClaimConfig => HttpContext.RequestServices.GetService<AuthenticationClaimConfig>() ?? AuthenticationClaimConfig.Default;

    [HttpPost(nameof(Login))]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(AccessTokenResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual async Task<IResult> Login([FromBody] LoginRequest login, [FromQuery] bool? useCookies, [FromQuery] bool? useSessionCookies)
    {
        if (!ModelState.IsValid)
            return TypedResults.ValidationProblem(new ValidationProblemDetails(ModelState).Errors);

        var signInManager = SignInManager;
        var useCookieScheme = useCookies == true || useSessionCookies == true;
        var isPersistent = useCookies == true && useSessionCookies != true;
        var targetScheme = useCookieScheme ? IdentityConstants.ApplicationScheme : IdentityConstants.BearerScheme;
        var isMfaEnforced = MfaAuthorization.IsMfaEnforced(AuthorizationOptions.Value);
        // Never select the bearer scheme before two-factor verification when MFA is enforced,
        // because BearerTokenHandler writes the token body directly during SignInAsync and has no sign-out handler.
        signInManager.AuthenticationScheme = isMfaEnforced && !useCookieScheme
            ? IdentityConstants.ApplicationScheme
            : targetScheme;

        var user = !string.IsNullOrEmpty(login.Email)
            ? await signInManager.UserManager.FindByEmailAsync(login.Email)
              ?? await signInManager.UserManager.FindByNameAsync(login.Email)
            : null;
        if (user == null)
        {
            await signInManager.LogSignInFailureAsync(user: null, "Password", "unknown_account", HttpContext);
            return TypedResults.Problem(IdentityLoginDefaults.InvalidLoginMessage, statusCode: StatusCodes.Status401Unauthorized);
        }

        if (isMfaEnforced)
        {
            var isTwoFactorEnabled = await signInManager.UserManager.GetTwoFactorEnabledAsync(user);
            if (!isTwoFactorEnabled)
                return await SignInForMfaSetupAsync(signInManager, user, login.Password, useCookieScheme);

            if (signInManager is not DrnSignInManager<TUser>)
            {
                if ((await signInManager.UserManager.GetValidTwoFactorProvidersAsync(user)).Count == 0)
                {
                    await signInManager.LogSignInFailureAsync(user, "Password", "not_allowed", HttpContext);
                    return TypedResults.Problem(IdentityLoginDefaults.InvalidLoginMessage, statusCode: StatusCodes.Status401Unauthorized);
                }

                if (await signInManager.IsTwoFactorClientRememberedAsync(user))
                {
                    await signInManager.ForgetTwoFactorClientAsync();
                    await signInManager.LogSignInFailureAsync(user, "Password", "mfa_required", HttpContext);
                    return TypedResults.Problem(IdentityLoginDefaults.InvalidLoginMessage, statusCode: StatusCodes.Status401Unauthorized);
                }
            }
        }

        var result = await signInManager.PasswordSignInAsync(user, login.Password, isPersistent, lockoutOnFailure: true);
        var stage = "Password";
        var enteredTwoFactorChallenge = result.RequiresTwoFactor;
        if (enteredTwoFactorChallenge)
        {
            signInManager.AuthenticationScheme = targetScheme;
            if (!string.IsNullOrEmpty(login.TwoFactorCode))
            {
                stage = "Authenticator";
                result = await signInManager.TwoFactorAuthenticatorSignInAsync(login.TwoFactorCode, isPersistent, rememberClient: !isMfaEnforced && isPersistent);
            }
            else if (!string.IsNullOrEmpty(login.TwoFactorRecoveryCode))
            {
                stage = "RecoveryCode";
                if (login.TwoFactorRecoveryCode.Length > IdentityLoginDefaults.MaxRecoveryCodeLength)
                {
                    await SignOutPendingTwoFactorAsync();
                    await signInManager.LogSignInFailureAsync(user, stage, "invalid_credentials", HttpContext);
                    return TypedResults.Problem(IdentityLoginDefaults.InvalidLoginMessage, statusCode: StatusCodes.Status401Unauthorized);
                }

                result = await signInManager.TwoFactorRecoveryCodeSignInAsync(login.TwoFactorRecoveryCode);
            }
            else
            {
                stage = "TwoFactor";
                await SignOutPendingTwoFactorAsync();
                await signInManager.LogSignInFailureAsync(user, stage, "missing_second_factor", HttpContext);
                return TypedResults.Problem(IdentityLoginDefaults.InvalidLoginMessage, statusCode: StatusCodes.Status401Unauthorized);
            }
        }

        if (!result.Succeeded)
        {
            if (enteredTwoFactorChallenge)
                await SignOutPendingTwoFactorAsync();
            if (signInManager is not DrnSignInManager<TUser>)
                await signInManager.LogSignInResultFailureAsync(user, stage, result, HttpContext);
            return TypedResults.Problem(IdentityLoginDefaults.InvalidLoginMessage, statusCode: StatusCodes.Status401Unauthorized);
        }

        if (isMfaEnforced && !enteredTwoFactorChallenge)
        {
            if (signInManager.AuthenticationScheme == IdentityConstants.ApplicationScheme &&
                !HttpContext.Response.HasStarted &&
                HttpContext.RequestServices?.GetService<IAuthenticationService>() is { } authenticationService &&
                await CanSignOutApplicationSchemeAsync())
                await authenticationService.SignOutAsync(HttpContext, IdentityConstants.ApplicationScheme, properties: null);
            await signInManager.LogSignInFailureAsync(user, stage, "mfa_required", HttpContext);
            return TypedResults.Problem(IdentityLoginDefaults.InvalidLoginMessage, statusCode: StatusCodes.Status401Unauthorized);
        }

        // The signInManager already produced the needed response in the form of a cookie or bearer token.
        return TypedResults.Empty;
    }

    private async Task<bool> CanSignOutApplicationSchemeAsync()
    {
        var schemes = HttpContext.RequestServices?.GetService<IAuthenticationSchemeProvider>();
        return schemes == null || await schemes.GetSchemeAsync(IdentityConstants.ApplicationScheme) != null;
    }

    private async Task SignOutPendingTwoFactorAsync()
    {
        if (HttpContext.RequestServices?.GetService<IAuthenticationService>() is { } authenticationService)
            await authenticationService.SignOutAsync(HttpContext, IdentityConstants.TwoFactorUserIdScheme, properties: null);
    }

    private async Task<IResult> SignInForMfaSetupAsync(SignInManager<TUser> signInManager, TUser user, string password, bool useCookieScheme)
    {
        var passwordCheck = await signInManager.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        if (!passwordCheck.Succeeded)
        {
            if (signInManager is not DrnSignInManager<TUser>)
                await signInManager.LogSignInResultFailureAsync(user, "Password", passwordCheck, HttpContext);
            return TypedResults.Problem(IdentityLoginDefaults.InvalidLoginMessage, statusCode: StatusCodes.Status401Unauthorized);
        }

        var expiresUtc = TimeProvider.GetUtcNow().Add(IdentityLoginDefaults.MfaSetupCredentialLifetime);
        return useCookieScheme
            ? await IssueSetupCookieAsync(signInManager, user, expiresUtc)
            : await IssueSetupBearerTokenAsync(signInManager, user, expiresUtc);
    }

    private static async Task<IResult> IssueSetupCookieAsync(SignInManager<TUser> signInManager, TUser user, DateTimeOffset expiresUtc)
    {
        await signInManager.SignInAsync(user, new AuthenticationProperties
        {
            AllowRefresh = false,
            ExpiresUtc = expiresUtc,
            IsPersistent = false
        }, MfaClaimValues.MfaSetupRequired);

        return TypedResults.Empty;
    }

    private async Task<IResult> IssueSetupBearerTokenAsync(SignInManager<TUser> signInManager, TUser user, DateTimeOffset expiresUtc)
    {
        var principal = await signInManager.CreateUserPrincipalAsync(user);
        if (principal.Identity is not ClaimsIdentity identity)
            throw new InvalidOperationException("The user principal must contain a claims identity.");

        identity.AddClaim(new Claim(ClaimConventions.AuthenticationMethod, MfaClaimValues.MfaSetupRequired));
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties
        {
            AllowRefresh = false,
            ExpiresUtc = expiresUtc
        }, $"{IdentityConstants.BearerScheme}:AccessToken");
        var protector = BearerTokenOptions.Get(IdentityConstants.BearerScheme).BearerTokenProtector;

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
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual async Task<IResult> Refresh([FromBody] RefreshRequest refreshRequest)
    {
        if (!ModelState.IsValid)
            return TypedResults.ValidationProblem(new ValidationProblemDetails(ModelState).Errors);

        var signInManager = SignInManager;
        var claimConfig = ClaimConfig;
        var refreshTokenProtector = BearerTokenOptions.Get(IdentityConstants.BearerScheme).RefreshTokenProtector;
        var refreshTicket = string.IsNullOrEmpty(refreshRequest.RefreshToken)
            ? null
            : refreshTokenProtector.Unprotect(refreshRequest.RefreshToken);

        // MFA-02: Stamp changes reject the next refresh; existing access tokens expire independently.
        // Cookie interval and recovery-operation boundaries are documented/tested in MfaRevocationTests.
        // Reject the /refresh attempt with a 401 if the token expired or the security stamp validation fails
        if (refreshTicket?.Properties.ExpiresUtc is not { } expiresUtc ||
            TimeProvider.GetUtcNow() >= expiresUtc ||
            !MfaPrincipal.HasSingleAccount(refreshTicket.Principal, claimConfig, requireSubject: true) ||
            MfaPrincipal.IsRestricted(refreshTicket.Principal) ||
            await signInManager.ValidateSecurityStampAsync(refreshTicket.Principal) is not { } user)
        {
            await signInManager.LogIdentityEventAsync(user: null, HostingLogEvents.IdentityRevocation, "rejected", "refresh_invalid", LogLevel.Warning, HttpContext);
            return TypedResults.Challenge();
        }

        // Apply the same email, phone and account confirmation rules as sign-in.
        if (!await signInManager.CanSignInAsync(user) ||
            !await ConfirmedEmailAuthentication.IsTicketCurrentAsync(HttpContext.RequestServices, user, refreshTicket.Principal))
        {
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "rejected", "refresh_not_allowed", LogLevel.Warning, HttpContext);
            return TypedResults.Challenge();
        }

        var newPrincipal = await signInManager.CreateUserPrincipalAsync(user);
        // Existing auth_time is preserved without renewal-time promotion. Verified MFA time/assurance
        // checks are opt-in through MfaPrincipal; provider evidence issuance remains MFA-07.
        if (!MfaClaimPreservation.Preserve(refreshTicket.Principal, newPrincipal, claimConfig))
        {
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "rejected", "refresh_evidence_mismatch", LogLevel.Warning, HttpContext);
            return TypedResults.Challenge();
        }

        return TypedResults.SignIn(newPrincipal, authenticationScheme: IdentityConstants.BearerScheme);
    }
}
