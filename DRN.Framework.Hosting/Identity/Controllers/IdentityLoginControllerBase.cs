// This file is licensed to you under the MIT license.

using System.Security.Claims;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using IdentitySignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace DRN.Framework.Hosting.Identity.Controllers;

internal static class IdentityLoginDefaults
{
    public const string PrimaryFactorStage = "Password";
    public const string InvalidLoginMessage = "Invalid email or password.";
    public const int MaxRecoveryCodeLength = 64;
    public static readonly TimeSpan MfaSetupCredentialLifetime = TimeSpan.FromMinutes(5);
}

[ApiController]
[AllowAnonymous]
[IdentityRequest]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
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

        if (login.Password is not { Length: > 0 and <= IdentityPasswordRecovery.MaxNewPasswordLength })
            return InvalidLogin();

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

        var user = await FindAccountAsync(signInManager.UserManager, login.Email, isMfaEnforced);
        if (user == null)
        {
            IdentityApiHelper.PerformMissingAccountCheck(HttpContext);
            await signInManager.LogSignInFailureAsync(user: null, IdentityLoginDefaults.PrimaryFactorStage, "unknown_account", HttpContext);
            return InvalidLogin();
        }

        if (isMfaEnforced && await CheckMfaRequirementsAsync(signInManager, user, login.Password, useCookieScheme) is { } response)
            return response;

        var result = await DrnSignInManager<TUser>.BeginInlineLoginAsync(HttpContext, signInManager, user, login.Password, isPersistent);
        if (result.RequiresTwoFactor)
        {
            signInManager.AuthenticationScheme = targetScheme;
            return await CompleteChallengeAsync(signInManager, user, login, isPersistent, isMfaEnforced);
        }

        if (!result.Succeeded)
        {
            if (signInManager is not DrnSignInManager<TUser>)
                await signInManager.LogSignInResultFailureAsync(user, IdentityLoginDefaults.PrimaryFactorStage, result, HttpContext);
            return InvalidLogin();
        }

        if (!isMfaEnforced) return TypedResults.Empty;
        return await RejectIncompleteSignInAsync(signInManager, user);
    }

    private async Task<IResult> RejectIncompleteSignInAsync(SignInManager<TUser> signInManager, TUser user)
    {
        if (signInManager.AuthenticationScheme == IdentityConstants.ApplicationScheme &&
            !HttpContext.Response.HasStarted &&
            HttpContext.RequestServices?.GetService<IAuthenticationService>() is { } authenticationService &&
            await CanSignOutApplicationSchemeAsync())
            await authenticationService.SignOutAsync(HttpContext, IdentityConstants.ApplicationScheme, properties: null);
        await signInManager.LogSignInFailureAsync(user, IdentityLoginDefaults.PrimaryFactorStage, "mfa_required", HttpContext);
        return InvalidLogin();
    }

    private static async Task<TUser?> FindAccountAsync(UserManager<TUser> users, string identifier, bool enforceMfa)
    {
        if (users.SupportsUserEmail)
            return IdentityApiHelper.IsValidEmail(identifier) ? await users.FindByEmailAsync(identifier) : null;
        return !enforceMfa && !string.IsNullOrWhiteSpace(identifier) ? await users.FindByNameAsync(identifier) : null;
    }

    private async Task<IResult?> CheckMfaRequirementsAsync(SignInManager<TUser> manager, TUser user, string password, bool useCookieScheme)
    {
        if (!await manager.UserManager.GetTwoFactorEnabledAsync(user))
            return await SignInForMfaSetupAsync(manager, user, password, useCookieScheme);
        if (manager is DrnSignInManager<TUser>) return null;

        if ((await manager.UserManager.GetValidTwoFactorProvidersAsync(user)).Count == 0)
        {
            await manager.LogSignInFailureAsync(user, IdentityLoginDefaults.PrimaryFactorStage, "not_allowed", HttpContext);
            return InvalidLogin();
        }
        if (!await manager.IsTwoFactorClientRememberedAsync(user)) return null;
        await manager.ForgetTwoFactorClientAsync();
        await manager.LogSignInFailureAsync(user, IdentityLoginDefaults.PrimaryFactorStage, "mfa_required", HttpContext);
        return InvalidLogin();
    }

    private async Task<IResult> CompleteChallengeAsync(SignInManager<TUser> manager, TUser user, LoginRequest login,
        bool isPersistent, bool enforceMfa)
    {
        string stage;
        IdentitySignInResult result;
        if (!string.IsNullOrEmpty(login.TwoFactorCode))
        {
            stage = "Authenticator";
            result = await DrnAuthenticatorTokenProvider<TUser>.SignInAsync(manager, login.TwoFactorCode, isPersistent,
                rememberClient: !enforceMfa && isPersistent);
        }
        else if (login.TwoFactorRecoveryCode is { Length: > 0 and <= IdentityLoginDefaults.MaxRecoveryCodeLength } code)
        {
            stage = "RecoveryCode";
            result = await manager.TwoFactorRecoveryCodeSignInAsync(code);
        }
        else
        {
            var missing = string.IsNullOrEmpty(login.TwoFactorRecoveryCode);
            await manager.LogSignInFailureAsync(user, missing ? "TwoFactor" : "RecoveryCode",
                missing ? "missing_second_factor" : "invalid_credentials", HttpContext);
            return InvalidLogin();
        }

        if (result.Succeeded) return TypedResults.Empty;
        if (manager is not DrnSignInManager<TUser>)
            await manager.LogSignInResultFailureAsync(user, stage, result, HttpContext);
        return InvalidLogin();
    }

    private static ProblemHttpResult InvalidLogin() =>
        TypedResults.Problem(IdentityLoginDefaults.InvalidLoginMessage, statusCode: StatusCodes.Status401Unauthorized);

    private async Task<bool> CanSignOutApplicationSchemeAsync()
    {
        var schemes = HttpContext.RequestServices?.GetService<IAuthenticationSchemeProvider>();
        return schemes == null || await schemes.GetSchemeAsync(IdentityConstants.ApplicationScheme) != null;
    }

    private async Task<IResult> SignInForMfaSetupAsync(SignInManager<TUser> signInManager, TUser user, string password, bool useCookieScheme)
    {
        var passwordCheck = await signInManager.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        if (!passwordCheck.Succeeded)
        {
            if (signInManager is not DrnSignInManager<TUser>)
                await signInManager.LogSignInResultFailureAsync(user, IdentityLoginDefaults.PrimaryFactorStage, passwordCheck, HttpContext);
            return InvalidLogin();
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
        // Provision before issuing a bearer ticket. Unlike a cookie it cannot be renewed in place on first use.
        if (signInManager is DrnSignInManager<TUser> &&
            !(await IdentityAuthenticatorSetup.GetOrCreateKeyAsync(HttpContext, signInManager, user, issuingBearer: true)).Result.Succeeded)
            return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);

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

        // Refresh checks the stamp and lockout even in standalone hosts without the built-in session validator.
        if (!await signInManager.CanSignInAsync(user) ||
            (signInManager.UserManager.SupportsUserLockout && await signInManager.UserManager.IsLockedOutAsync(user)) ||
            !await ConfirmedEmailAuthentication.IsTicketCurrentAsync(
                HttpContext.RequestServices.GetServices<IConfirmedEmailTicketValidator<TUser>>()
                    .Where(validator => validator is not IdentitySessionValidator<TUser>), user, refreshTicket.Principal))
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
