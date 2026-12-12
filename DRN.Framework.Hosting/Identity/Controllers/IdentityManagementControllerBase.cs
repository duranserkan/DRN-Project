// This file is licensed to you under the MIT license.

using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity.Controllers;

[ApiController]
public abstract class IdentityManagementControllerBase<TUser> : ControllerBase
    where TUser : class
{
    private SignInManager<TUser> SignInManager => HttpContext.RequestServices.GetRequiredService<SignInManager<TUser>>();
    private IIdentityConfirmationService ConfirmationService => HttpContext.RequestServices.GetRequiredService<IIdentityConfirmationService>();

    [Sensitive(false, Justification = "Email confirmation endpoint descriptor.")]
    public abstract ApiEndpoint EmailEndpoint { get; }

    [HttpPost(nameof(TwoFactorAuth))]
    [Authorize(IdentityMfaPolicy.Enrollment)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(TwoFactorResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual async Task<IResult> TwoFactorAuth([FromBody] TwoFactorRequest tfaRequest)
    {
        if (!ModelState.IsValid)
            return TypedResults.ValidationProblem(new ValidationProblemDetails(ModelState).Errors);

        var signInManager = SignInManager;
        var userManager = signInManager.UserManager;
        if (await userManager.GetUserAsync(User) is not { } user)
            return TypedResults.NotFound();

        var isTwoFactorEnabled = await userManager.GetTwoFactorEnabledAsync(user);
        var mfaConfig = HttpContext.RequestServices.GetService<AuthenticationClaimConfig>() ?? AuthenticationClaimConfig.Default;
        var enforced = MfaAuthorization.IsMfaEnforced(HttpContext.RequestServices.GetRequiredService<IOptions<AuthorizationOptions>>().Value);
        if (!IdentityMfaPolicy.CanManage(User, isTwoFactorEnabled, enforced, mfaConfig))
            return TypedResults.StatusCode(StatusCodes.Status403Forbidden);

        // TODO(MFA-01): Require fresh, replay-resistant verification of an enrolled factor
        // before disabling/replacing it or regenerating recovery codes; preserve the initial enrollment flow.
        // The factor and its MFA proof must belong to the final authorized account.
        var willBeEnabled = !tfaRequest.ResetSharedKey && (tfaRequest.Enable ?? isTwoFactorEnabled);
        if (tfaRequest.ResetRecoveryCodes && !willBeEnabled)
            return IdentityApiHelper.CreateValidationProblem("RequiresEnrollment", "Enable the authenticator before generating recovery codes.");

        var error = await UpdateTwoFactorSettingsAsync(signInManager, userManager, user, tfaRequest, isTwoFactorEnabled);
        if (error != null)
            return error;

        // TODO(MFA-03): Define lost-factor and administrative recovery controls, attempt limits,
        // single-use recovery credentials, and out-of-band notifications for factor changes.
        string[]? recoveryCodes = null;
        if (tfaRequest.ResetRecoveryCodes || (tfaRequest.Enable == true && await userManager.CountRecoveryCodesAsync(user) == 0))
        {
            var recoveryCodesEnumerable = await userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
            recoveryCodes = recoveryCodesEnumerable?.ToArray();
            if (recoveryCodes is { Length: > 0 })
            {
                await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "generated",
                    tfaRequest.ResetRecoveryCodes ? "recovery_codes_regenerated" : "recovery_codes_generated",
                    LogLevel.Information, HttpContext);
            }
            else
            {
                recoveryCodes = null;
                await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed",
                    "recovery_codes_generation_failed", LogLevel.Warning, HttpContext);
                if (tfaRequest.ResetRecoveryCodes)
                    return IdentityApiHelper.CreateValidationProblem("RecoveryCodeGenerationFailed", "Unable to generate recovery codes.");
            }
        }

        if (tfaRequest.ForgetMachine)
        {
            await signInManager.ForgetTwoFactorClientAsync();
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged,
                "forgotten", "two_factor_client_forgotten", LogLevel.Information, HttpContext);
        }

        var enabled = await userManager.GetTwoFactorEnabledAsync(user);
        string? key = null;
        if (!enabled)
        {
            key = await userManager.GetAuthenticatorKeyAsync(user);
            if (string.IsNullOrEmpty(key))
            {
                var reset = await userManager.ResetAuthenticatorKeyAsync(user);
                if (!reset.Succeeded) return IdentityApiHelper.CreateValidationProblem(reset);
                await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged,
                    "generated", "shared_key_generated", LogLevel.Information, HttpContext);
                key = await userManager.GetAuthenticatorKeyAsync(user);
            }

            if (string.IsNullOrEmpty(key))
                throw new NotSupportedException("The user manager must produce an authenticator key after reset.");
        }

        return TypedResults.Ok(new TwoFactorResponse
        {
            SharedKey = key ?? string.Empty,
            RecoveryCodes = recoveryCodes,
            RecoveryCodesLeft = recoveryCodes?.Length ?? await userManager.CountRecoveryCodesAsync(user),
            IsTwoFactorEnabled = enabled,
            IsMachineRemembered = await signInManager.IsTwoFactorClientRememberedAsync(user)
        });
    }

    private async Task<IResult?> UpdateTwoFactorSettingsAsync(SignInManager<TUser> signInManager, UserManager<TUser> userManager,
        TUser user, TwoFactorRequest tfaRequest, bool isTwoFactorEnabled)
    {
        if (tfaRequest.Enable == true)
        {
            if (tfaRequest.ResetSharedKey)
                return IdentityApiHelper.CreateValidationProblem("CannotResetSharedKeyAndEnable",
                    "Resetting the 2fa shared key must disable 2fa until a 2fa token based on the new shared key is validated.");

            if (string.IsNullOrEmpty(tfaRequest.TwoFactorCode))
                return IdentityApiHelper.CreateValidationProblem("RequiresTwoFactor",
                    "No 2fa token was provided by the request. A valid 2fa token is required to enable 2fa.");

            if (!await userManager.VerifyTwoFactorTokenAsync(user, userManager.Options.Tokens.AuthenticatorTokenProvider, tfaRequest.TwoFactorCode))
            {
                await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged,
                    "failed", "setup_verification_failed", LogLevel.Warning, HttpContext);
                return IdentityApiHelper.CreateValidationProblem("InvalidTwoFactorCode",
                    "The 2fa token provided by the request was invalid. A valid 2fa token is required to enable 2fa.");
            }

            if (!isTwoFactorEnabled)
            {
                var enable = await userManager.SetTwoFactorEnabledAsync(user, true);
                if (!enable.Succeeded) return IdentityApiHelper.CreateValidationProblem(enable);
                await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged,
                    "enabled", "authenticator_enabled", LogLevel.Information, HttpContext);
            }
        }
        else if (tfaRequest.Enable == false || tfaRequest.ResetSharedKey)
        {
            var reset = await DisableTwoFactorAsync(userManager, user);
            if (!reset.Succeeded) return IdentityApiHelper.CreateValidationProblem(reset);
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged,
                tfaRequest.ResetSharedKey ? "reset" : "disabled",
                tfaRequest.ResetSharedKey ? "shared_key_reset" : "authenticator_disabled",
                LogLevel.Warning, HttpContext);

            if (isTwoFactorEnabled && await ShouldSignOutApplicationCookieAsync(userManager, user))
            {
                await signInManager.SignOutAsync();
                await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation,
                    "forced", "two_factor_disabled_sign_out", LogLevel.Warning, HttpContext);
            }
        }

        return null;
    }

    private async Task<bool> ShouldSignOutApplicationCookieAsync(UserManager<TUser> userManager, TUser user)
    {
        var authService = HttpContext.RequestServices?.GetService<IAuthenticationService>();
        if (authService == null)
            return false;

        var schemes = HttpContext.RequestServices?.GetService<IAuthenticationSchemeProvider>();
        if (schemes == null || await schemes.GetSchemeAsync(IdentityConstants.BearerScheme) != null)
        {
            var bearer = await authService.AuthenticateAsync(HttpContext, IdentityConstants.BearerScheme);
            if (bearer?.Succeeded == true)
                return false;
        }

        if (schemes == null || await schemes.GetSchemeAsync(IdentityConstants.ApplicationScheme) != null)
        {
            var cookie = await authService.AuthenticateAsync(HttpContext, IdentityConstants.ApplicationScheme);
            if (cookie is not { Succeeded: true, Principal: not null })
                return false;

            var currentUserId = await userManager.GetUserIdAsync(user);
            var cookieUserId = userManager.GetUserId(cookie.Principal);
            return !string.IsNullOrEmpty(currentUserId) &&
                   string.Equals(currentUserId, cookieUserId, StringComparison.Ordinal);
        }

        return false;
    }

    /// <summary>
    /// Disables two-factor authentication, clears stored recovery codes, and resets the authenticator key through <see cref="UserManager{TUser}"/>.
    /// </summary>
    protected virtual async Task<IdentityResult> DisableTwoFactorAsync(UserManager<TUser> userManager, TUser user)
    {
        var store = HttpContext.RequestServices?.GetService<IUserStore<TUser>>();
        if (store is IUserAuthenticatorKeyStore<TUser> authKeyStore)
        {
            await authKeyStore.SetAuthenticatorKeyAsync(user, userManager.GenerateNewAuthenticatorKey(), HttpContext.RequestAborted);
            if (store is IUserTwoFactorRecoveryCodeStore<TUser> recoveryStore)
                await recoveryStore.ReplaceCodesAsync(user, [], HttpContext.RequestAborted);

            return await userManager.SetTwoFactorEnabledAsync(user, false);
        }

        var resetKey = await userManager.ResetAuthenticatorKeyAsync(user);
        if (!resetKey.Succeeded)
            return resetKey;

        if (userManager.SupportsUserTwoFactorRecoveryCodes)
        {
            var cleared = await userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, 0);
            if (cleared == null)
                return IdentityResult.Failed(new IdentityError
                {
                    Code = "RecoveryCodeClearFailed",
                    Description = "Unable to clear two-factor recovery codes."
                });
        }

        return await userManager.SetTwoFactorEnabledAsync(user, false);
    }

    [HttpGet(nameof(GetInfo))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(InfoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual async Task<IResult> GetInfo()
    {
        var userManager = SignInManager.UserManager;
        if (await userManager.GetUserAsync(User) is not { } user)
            return TypedResults.NotFound();

        return TypedResults.Ok(await IdentityApiHelper.CreateInfoResponseAsync(user, userManager));
    }

    [HttpPost(nameof(PostInfo))]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(InfoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual async Task<IResult> PostInfo([FromBody] InfoRequest infoRequest)
    {
        if (!ModelState.IsValid)
            return TypedResults.ValidationProblem(new ValidationProblemDetails(ModelState).Errors);

        var signInManager = SignInManager;
        var userManager = signInManager.UserManager;
        if (await userManager.GetUserAsync(User) is not { } user)
        {
            return TypedResults.NotFound();
        }

        if (!string.IsNullOrEmpty(infoRequest.NewEmail) && !IdentityApiHelper.IsValidEmail(infoRequest.NewEmail))
        {
            return IdentityApiHelper.CreateValidationProblem(IdentityResult.Failed(userManager.ErrorDescriber.InvalidEmail(infoRequest.NewEmail)));
        }

        if (!string.IsNullOrEmpty(infoRequest.NewPassword))
        {
            if (string.IsNullOrEmpty(infoRequest.OldPassword))
            {
                return IdentityApiHelper.CreateValidationProblem("OldPasswordRequired",
                    "The old password is required to set a new password. If the old password is forgotten, use /resetPassword.");
            }

            var changePasswordResult = await userManager.ChangePasswordAsync(user, infoRequest.OldPassword, infoRequest.NewPassword);
            if (!changePasswordResult.Succeeded)
            {
                return IdentityApiHelper.CreateValidationProblem(changePasswordResult);
            }
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation,
                "completed", "password_changed", LogLevel.Information, HttpContext);
        }

        if (!string.IsNullOrEmpty(infoRequest.NewEmail))
        {
            var email = await userManager.GetEmailAsync(user);

            if (email != infoRequest.NewEmail && await CanSendEmailChangeAsync(infoRequest.NewEmail))
            {
                await ConfirmationService.SendConfirmationEmailAsync(user, userManager, HttpContext, EmailEndpoint, infoRequest.NewEmail, isChange: true);
                await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation,
                    "initiated", "email_change_requested", LogLevel.Information, HttpContext);
            }
        }

        return TypedResults.Ok(await IdentityApiHelper.CreateInfoResponseAsync(user, userManager));
    }

    protected virtual Task<bool> CanSendEmailChangeAsync(string address) => Task.FromResult(true);
}
