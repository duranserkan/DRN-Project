// This file is licensed to you under the MIT license.

using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity.Controllers;

public sealed class AntiforgeryTokenResponse
{
    public required string HeaderName { get; init; }

    [Sensitive]
    public required string RequestToken { get; init; }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class IdentityAntiforgeryAttribute : Attribute, IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        if (await IdentityMfaPolicy.UsesBearerAsync(http)) return;
        if (!await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
            context.Result = new BadRequestResult();
    }
}

[ApiController]
public abstract class IdentityManagementControllerBase<TUser> : ControllerBase
    where TUser : class
{
    private SignInManager<TUser> SignInManager => HttpContext.RequestServices.GetRequiredService<SignInManager<TUser>>();

    private async Task<TUser?> GetAccountAsync(UserManager<TUser> users)
    {
        var claims = HttpContext.RequestServices.GetRequiredService<AuthenticationClaimConfig>();
        var subject = IdentityMfaPolicy.AccountSubject(User, claims);
        if (subject == null || await users.GetUserAsync(User) is not { } user) return null;
        return await users.GetUserIdAsync(user) == subject.Value ? user : null;
    }

    [Sensitive(false, Justification = "Email confirmation endpoint descriptor.")]
    public abstract ApiEndpoint EmailEndpoint { get; }

    [HttpGet(nameof(GetAntiforgeryToken))]
    [Authorize(IdentityMfaPolicy.BrowserEnrollment)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(AntiforgeryTokenResponse), StatusCodes.Status200OK)]
    public virtual IResult GetAntiforgeryToken()
    {
        if (Request.Headers.TryGetValue("Sec-Fetch-Site", out var site) && site != "same-origin")
            return TypedResults.StatusCode(StatusCodes.Status403Forbidden);
        if (Request.Headers.TryGetValue("Origin", out var origin) &&
            !string.Equals(origin.ToString(), $"{Request.Scheme}://{Request.Host.ToUriComponent()}", StringComparison.OrdinalIgnoreCase))
            return TypedResults.StatusCode(StatusCodes.Status403Forbidden);

        var tokens = HttpContext.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(HttpContext);
        if (string.IsNullOrEmpty(tokens.HeaderName) || string.IsNullOrEmpty(tokens.RequestToken))
            throw new InvalidOperationException("Cookie-authenticated management requests require an antiforgery header and request token.");

        return TypedResults.Ok(new AntiforgeryTokenResponse { HeaderName = tokens.HeaderName, RequestToken = tokens.RequestToken });
    }

    [HttpPost(nameof(TwoFactorAuth))]
    [IdentityAntiforgery]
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
        if (await GetAccountAsync(userManager) is not { } user)
            return TypedResults.NotFound();

        if (!userManager.SupportsUserTwoFactor || !userManager.SupportsUserAuthenticatorKey)
            return IdentityApiHelper.CreateValidationProblem("AuthenticatorUnavailable", "This store does not support authenticator management.");
        var isTwoFactorEnabled = await userManager.GetTwoFactorEnabledAsync(user);
        var mfaConfig = HttpContext.RequestServices.GetRequiredService<AuthenticationClaimConfig>();
        var enforced = MfaAuthorization.IsMfaEnforced(HttpContext.RequestServices.GetRequiredService<IOptions<AuthorizationOptions>>().Value);
        if (!IdentityMfaPolicy.CanManage(User, isTwoFactorEnabled, enforced, mfaConfig))
            return TypedResults.StatusCode(StatusCodes.Status403Forbidden);

        // TODO(MFA-01): Require fresh, replay-resistant verification of an enrolled factor
        // before disabling/replacing it or regenerating recovery codes; preserve the initial enrollment flow.
        // The factor and its MFA proof must belong to the final authorized account.
        if (ValidateRecoveryReset(tfaRequest, isTwoFactorEnabled, userManager.SupportsUserTwoFactorRecoveryCodes) is { } problem)
            return problem;

        var enrolling = !isTwoFactorEnabled && tfaRequest.Enable == true;
        var generateInitialCodes = enrolling && userManager.SupportsUserTwoFactorRecoveryCodes &&
                                   await userManager.CountRecoveryCodesAsync(user) == 0;
        var error = await UpdateTwoFactorSettingsAsync(signInManager, userManager, user, tfaRequest, isTwoFactorEnabled);
        if (error != null)
            return error;

        // TODO(MFA-03): Define lost-factor and administrative recovery controls, attempt limits,
        // single-use recovery credentials, and out-of-band notifications for factor changes.
        string[]? recoveryCodes = null;
        if (tfaRequest.ResetRecoveryCodes || generateInitialCodes)
        {
            recoveryCodes = await GenerateRecoveryCodesAsync(signInManager, user, tfaRequest.ResetRecoveryCodes);
            if (recoveryCodes == null && tfaRequest.ResetRecoveryCodes)
                return IdentityApiHelper.CreateValidationProblem("RecoveryCodeGenerationFailed", "Unable to generate recovery codes.");
        }

        return await CreateFactorResponseAsync(signInManager, user, tfaRequest.ForgetMachine, recoveryCodes, generateInitialCodes);
    }

    private static IResult? ValidateRecoveryReset(TwoFactorRequest request, bool enabled, bool supported)
    {
        if (!request.ResetRecoveryCodes) return null;
        if (request.Enable == true)
            return IdentityApiHelper.CreateValidationProblem("CannotEnableAndResetRecoveryCodes",
                "Complete enrollment and sign in with MFA before resetting recovery codes.");
        if (!enabled || request.Enable == false || request.ResetSharedKey)
            return IdentityApiHelper.CreateValidationProblem("RequiresEnrollment", "Enable the authenticator before generating recovery codes.");
        return supported ? null : IdentityApiHelper.CreateValidationProblem("RecoveryCodesUnavailable", "This store does not support recovery codes.");
    }

    private async Task<string[]?> GenerateRecoveryCodesAsync(SignInManager<TUser> signInManager, TUser user, bool regenerate)
    {
        string[]? codes = null;
        try
        {
            codes = (await signInManager.UserManager.GenerateNewTwoFactorRecoveryCodesAsync(user, 10))?.ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The caller reports explicit reset failure separately from a committed enrollment.
        }
        finally
        {
            if (codes is not { Length: > 0 } && HttpContext.RequestServices.GetService<IUserStore<TUser>>() is IStagedIdentityStore<TUser> store)
                store.DiscardChanges(user);
        }
        if (codes is { Length: > 0 })
        {
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "generated",
                regenerate ? "recovery_codes_regenerated" : "recovery_codes_generated", LogLevel.Information, HttpContext);
            return codes;
        }
        await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed",
            "recovery_codes_generation_failed", LogLevel.Warning, HttpContext);
        return null;
    }

    private async Task<IResult> CreateFactorResponseAsync(SignInManager<TUser> signInManager, TUser user, bool forgetMachine,
        string[]? recoveryCodes, bool generatedInitialCodes)
    {
        var userManager = signInManager.UserManager;
        if (forgetMachine)
        {
            await signInManager.ForgetTwoFactorClientAsync();
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged,
                "forgotten", "two_factor_client_forgotten", LogLevel.Information, HttpContext);
        }

        var enabled = await userManager.GetTwoFactorEnabledAsync(user);
        string? key = null;
        if (!enabled)
        {
            var provision = await IdentityMfaPolicy.GetOrCreateAuthenticatorKeyAsync(HttpContext, signInManager, user);
            if (!provision.Result.Succeeded) return IdentityApiHelper.CreateValidationProblem(provision.Result);
            key = provision.Key;
        }

        var count = recoveryCodes?.Length ?? 0;
        if (recoveryCodes == null && !generatedInitialCodes && userManager.SupportsUserTwoFactorRecoveryCodes)
            count = await userManager.CountRecoveryCodesAsync(user);
        return TypedResults.Ok(new TwoFactorResponse
        {
            SharedKey = key ?? string.Empty,
            RecoveryCodes = recoveryCodes,
            RecoveryCodesLeft = count,
            IsTwoFactorEnabled = enabled,
            IsMachineRemembered = await signInManager.IsTwoFactorClientRememberedAsync(user)
        });
    }

    private async Task<IResult?> UpdateTwoFactorSettingsAsync(SignInManager<TUser> signInManager, UserManager<TUser> userManager,
        TUser user, TwoFactorRequest tfaRequest, bool isTwoFactorEnabled)
    {
        if (tfaRequest.Enable != true)
            return tfaRequest.Enable == false || tfaRequest.ResetSharedKey
                ? await RemoveFactorAsync(signInManager, user, tfaRequest.ResetSharedKey, isTwoFactorEnabled)
                : null;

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
        if (isTwoFactorEnabled) return null;
        var enable = await userManager.SetTwoFactorEnabledAsync(user, true);
        if (!enable.Succeeded) return IdentityApiHelper.CreateValidationProblem(enable);
        await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged,
            "enabled", "authenticator_enabled", LogLevel.Information, HttpContext);
        return null;
    }

    private async Task<IResult?> RemoveFactorAsync(SignInManager<TUser> signInManager, TUser user, bool resetKey, bool wasEnabled)
    {
        var userManager = signInManager.UserManager;
        var revokeCookie = wasEnabled && await ShouldSignOutApplicationCookieAsync();
        var reset = await DisableTwoFactorAsync(userManager, user);
        if (!reset.Succeeded) return IdentityApiHelper.CreateValidationProblem(reset);
        if (revokeCookie)
        {
            await IdentityApplicationCookieEvents.SignOutApplicationLocallyAsync(HttpContext);
            DrnSignInManager<TUser>.ClearPrincipal(HttpContext);
        }

        await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged,
            resetKey ? "reset" : "disabled", resetKey ? "shared_key_reset" : "authenticator_disabled", LogLevel.Warning, HttpContext);
        if (revokeCookie)
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation,
                "forced", "two_factor_disabled_sign_out", LogLevel.Warning, HttpContext);

        return null;
    }

    private async Task<bool> ShouldSignOutApplicationCookieAsync()
    {
        var services = HttpContext.RequestServices;
        if (services == null || services.GetService<IAuthenticationService>() is not { } authService)
            return false;

        var schemes = services.GetService<IAuthenticationSchemeProvider>();
        if ((schemes == null || await schemes.GetSchemeAsync(IdentityConstants.BearerScheme) != null) &&
            await IdentityMfaPolicy.UsesBearerAsync(HttpContext))
            return false;

        if (schemes == null || await schemes.GetSchemeAsync(IdentityConstants.ApplicationScheme) != null)
        {
            var cookie = await authService.AuthenticateAsync(HttpContext, IdentityConstants.ApplicationScheme);
            if (cookie is not { Succeeded: true, Principal: not null })
                return false;

            var claims = services.GetRequiredService<AuthenticationClaimConfig>();
            return IdentityMfaPolicy.SameAccount(IdentityMfaPolicy.AccountSubject(User, claims),
                IdentityMfaPolicy.AccountSubject(cookie.Principal, claims));
        }

        return false;
    }

    /// <summary>
    /// Disables two-factor authentication, clears stored recovery codes, and resets the authenticator key through <see cref="UserManager{TUser}"/>.
    /// </summary>
    protected virtual async Task<IdentityResult> DisableTwoFactorAsync(UserManager<TUser> userManager, TUser user)
    {
        if (HttpContext.RequestServices.GetService<IUserStore<TUser>>() is not IStagedIdentityStore<TUser> store)
            return IdentityResult.Failed(new IdentityError
            {
                Code = "AtomicRemovalUnavailable",
                Description = "This store does not support atomic factor removal."
            });

        var committed = false;
        try
        {
            await store.SetAuthenticatorKeyAsync(user, userManager.GenerateNewAuthenticatorKey(), HttpContext.RequestAborted);
            await store.ReplaceCodesAsync(user, [], HttpContext.RequestAborted);
            HttpContext.RequestAborted.ThrowIfCancellationRequested();
            var result = await userManager.SetTwoFactorEnabledAsync(user, false);
            committed = result.Succeeded;
            return result;
        }
        finally
        {
            if (!committed) store.DiscardChanges(user);
        }
    }

    [HttpGet(nameof(GetInfo))]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(InfoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual async Task<IResult> GetInfo()
    {
        var userManager = SignInManager.UserManager;
        if (await GetAccountAsync(userManager) is not { } user)
            return TypedResults.NotFound();

        return TypedResults.Ok(await IdentityApiHelper.CreateInfoResponseAsync(user, userManager));
    }

    [HttpPost(nameof(PostInfo))]
    [IdentityAntiforgery]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(InfoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual async Task<IResult> PostInfo([FromBody] InfoRequest infoRequest)
    {
        if (!ModelState.IsValid)
            return TypedResults.ValidationProblem(new ValidationProblemDetails(ModelState).Errors);

        var signInManager = SignInManager;
        var userManager = signInManager.UserManager;
        if (await GetAccountAsync(userManager) is not { } user)
        {
            return TypedResults.NotFound();
        }

        if (!string.IsNullOrEmpty(infoRequest.NewEmail) && !IdentityApiHelper.IsValidAccountEmail(infoRequest.NewEmail, userManager.Options))
        {
            return IdentityApiHelper.CreateValidationProblem(IdentityResult.Failed(userManager.ErrorDescriber.InvalidEmail(infoRequest.NewEmail)));
        }

        var requestChange = false;
        if (!string.IsNullOrEmpty(infoRequest.NewEmail))
        {
            if (IdentityEmailDelivery.ReserveCallerAdmission(HttpContext) == IdentityEmailAdmission.QueueUnavailable)
                return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
            requestChange = await CanSendEmailChangeAsync(infoRequest.NewEmail);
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

        if (requestChange)
            await QueueEmailChangeAsync(signInManager, user, infoRequest.NewEmail!);

        return TypedResults.Ok(await IdentityApiHelper.CreateInfoResponseAsync(user, userManager));
    }

    private async Task QueueEmailChangeAsync(SignInManager<TUser> manager, TUser user, string address)
    {
        var users = manager.UserManager;
        var queued = false;
        try
        {
            var id = await users.GetUserIdAsync(user);
            var stamp = users.SupportsUserSecurityStamp ? await users.GetSecurityStampAsync(user) : null;
            queued = HttpContext.RequestServices.GetRequiredService<RegistrationEmailQueue>()
                .TryEnqueue<TUser>(HttpContext, address, EmailEndpoint, id, stamp);
        }
        catch (Exception) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            // A password change may already have committed. Record delivery failure independently.
        }
        await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation,
            queued ? "initiated" : "failed", queued ? "email_change_requested" : "email_change_dispatch_failed",
            queued ? LogLevel.Information : LogLevel.Warning, HttpContext);
    }

    protected virtual Task<bool> CanSendEmailChangeAsync(string address) => Task.FromResult(true);
}
