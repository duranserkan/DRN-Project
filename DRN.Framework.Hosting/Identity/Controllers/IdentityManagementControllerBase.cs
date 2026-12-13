// This file is licensed to you under the MIT license.

using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity.Controllers;

public sealed class AntiforgeryTokenResponse
{
    public required string HeaderName { get; init; }

    [Sensitive]
    public required string RequestToken { get; init; }
}

[AttributeUsage(AttributeTargets.Parameter)]
internal sealed class FromSingleHeaderAttribute : FromHeaderAttribute, IBinderTypeProviderMetadata
{
    public Type BinderType => typeof(SingleHeaderModelBinder);
}

internal sealed class SingleHeaderModelBinder : IModelBinder
{
    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        // Only absence is optional. Keep empty and repeated values distinct from a missing header.
        if (bindingContext.HttpContext.Request.Headers.TryGetValue(bindingContext.FieldName, out var values))
            bindingContext.Result = ModelBindingResult.Success(values is [string value] ? value : string.Empty);
        return Task.CompletedTask;
    }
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
[IdentityRequest]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public abstract class IdentityManagementControllerBase<TUser> : ControllerBase
    where TUser : class
{
    private SignInManager<TUser> SignInManager => HttpContext.RequestServices.GetRequiredService<SignInManager<TUser>>();

    private Task<TUser?> GetAccountAsync(UserManager<TUser> users) =>
        IdentityMfaPolicy.GetAccountAsync(users, User, HttpContext.RequestServices.GetRequiredService<AuthenticationClaimConfig>());

    [Sensitive(false, Justification = "Email confirmation endpoint descriptor.")]
    public abstract ApiEndpoint EmailEndpoint { get; }

    [HttpGet(nameof(GetAntiforgeryToken))]
    [Authorize(IdentityMfaPolicy.BrowserEnrollment)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(AntiforgeryTokenResponse), StatusCodes.Status200OK)]
    public virtual IResult GetAntiforgeryToken(
        [FromSingleHeader(Name = "Sec-Fetch-Site")] string? fetchSite,
        [FromSingleHeader(Name = "Origin")] string? origin)
    {
        if (fetchSite != null && fetchSite != "same-origin")
            return TypedResults.StatusCode(StatusCodes.Status403Forbidden);
        if (origin != null &&
            !string.Equals(origin, $"{Request.Scheme}://{Request.Host.ToUriComponent()}", StringComparison.OrdinalIgnoreCase))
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
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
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

        if (ValidateRecoveryReset(tfaRequest, isTwoFactorEnabled, userManager.SupportsUserTwoFactorRecoveryCodes) is { } problem)
            return problem;
        if (tfaRequest.Enable == true && tfaRequest.ResetSharedKey)
            return IdentityApiHelper.CreateValidationProblem("CannotResetSharedKeyAndEnable",
                "Resetting the 2fa shared key must disable 2fa until a 2fa token based on the new shared key is validated.");

        var change = GetChange(tfaRequest, isTwoFactorEnabled);
        if (change is not null and not FactorChange.ResetSetup && string.IsNullOrEmpty(tfaRequest.TwoFactorCode))
        {
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged,
                "failed", "authenticator_proof_required", LogLevel.Warning, HttpContext);
            return IdentityApiHelper.CreateValidationProblem("RequiresTwoFactor", "A new authenticator code is required.");
        }

        FactorChangeResult? result = null;
        if (change.HasValue)
        {
            result = change == FactorChange.ResetSetup && MfaPrincipal.HasState(User, MfaClaimValues.MfaSetupRequired) &&
                !await IdentityMfaPolicy.UsesBearerAsync(HttpContext)
                ? await ResetSetupCookieAsync(signInManager, user, mfaConfig)
                : await IdentityFactorProof.ApplyAsync(HttpContext, signInManager, user, tfaRequest.TwoFactorCode,
                    change.Value, DisableTwoFactorAsync);
            if (GetFactorError(result) is { } error) return error;
        }

        return await CompleteFactorRequestAsync(signInManager, user, tfaRequest, isTwoFactorEnabled, change, result);
    }

    private async Task<FactorChangeResult> ResetSetupCookieAsync(SignInManager<TUser> manager, TUser user, AuthenticationClaimConfig claims)
    {
        var cookie = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (cookie is not { Succeeded: true, Principal: { } original } ||
            !MfaPrincipal.HasState(original, MfaClaimValues.MfaSetupRequired) ||
            !IdentityMfaPolicy.SameAccount(IdentityMfaPolicy.AccountSubject(User, claims), IdentityMfaPolicy.AccountSubject(original, claims)))
            return new(FactorChangeStatus.Rejected);

        AuthenticationTicket? renewal = null;
        var result = await IdentityFactorProof.ApplyAsync(HttpContext, manager, user, null, FactorChange.ResetSetup, async (users, account) =>
        {
            if (await manager.ValidateSecurityStampAsync(original) == null)
                return IdentityResult.Failed(users.ErrorDescriber.InvalidToken());
            var reset = await DisableTwoFactorAsync(users, account);
            if (!reset.Succeeded) return reset;
            renewal = await IdentityAuthenticatorSetup.CreateRenewalAsync(manager, account, original, cookie.Properties, claims);
            return renewal == null ? IdentityResult.Failed(users.ErrorDescriber.InvalidToken()) : reset;
        });
        if (result.Status == FactorChangeStatus.Applied && renewal != null)
            await HttpContext.SignInAsync(renewal.AuthenticationScheme, renewal.Principal, renewal.Properties);
        return result;
    }

    private static IResult? GetFactorError(FactorChangeResult result) => result switch
    {
        { Status: FactorChangeStatus.Unavailable } => TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable),
        { Failure: { } failure } => IdentityApiHelper.CreateValidationProblem(failure),
        { Status: FactorChangeStatus.ReplacementFailed } =>
            IdentityApiHelper.CreateValidationProblem("RecoveryCodeGenerationFailed", "Unable to generate recovery codes."),
        { Status: FactorChangeStatus.Applied } => null,
        _ => IdentityApiHelper.CreateValidationProblem("InvalidTwoFactorCode", "Unable to verify the authenticator code.")
    };

    private async Task<IResult> CompleteFactorRequestAsync(SignInManager<TUser> signInManager, TUser user,
        TwoFactorRequest tfaRequest, bool isTwoFactorEnabled, FactorChange? change, FactorChangeResult? result)
    {
        // Do not revoke a client or its session on a failed verification or commit.
        var removing = change is FactorChange.Remove or FactorChange.ResetSetup;
        if (removing)
            await CompleteRemovalAsync(signInManager, user, tfaRequest.ResetSharedKey, isTwoFactorEnabled);
        var enabled = change.HasValue ? !removing : isTwoFactorEnabled;
        var response = await CreateFactorResponseAsync(signInManager, user, enabled, tfaRequest.ForgetMachine, result);
        if (response is not Ok<TwoFactorResponse>) return response;
        if (tfaRequest.ForgetMachine)
        {
            await signInManager.ForgetTwoFactorClientAsync();
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged,
                "forgotten", "two_factor_client_forgotten", LogLevel.Information, HttpContext);
        }
        return response;
    }

    private static FactorChange? GetChange(TwoFactorRequest request, bool enrolled)
    {
        if (request.Enable == false || request.ResetSharedKey)
            return enrolled ? FactorChange.Remove : FactorChange.ResetSetup;
        if (request.Enable == true) return enrolled ? FactorChange.Verify : FactorChange.Enroll;
        return request.ResetRecoveryCodes ? FactorChange.ReplaceRecoveryCodes : null;
    }

    private static ValidationProblem? ValidateRecoveryReset(TwoFactorRequest request, bool enabled, bool supported)
    {
        if (!request.ResetRecoveryCodes) return null;
        if (request.Enable == true)
            return IdentityApiHelper.CreateValidationProblem("CannotEnableAndResetRecoveryCodes",
                "Complete enrollment and sign in with MFA before resetting recovery codes.");
        if (!enabled || request.Enable == false || request.ResetSharedKey)
            return IdentityApiHelper.CreateValidationProblem("RequiresEnrollment", "Enable the authenticator before generating recovery codes.");
        return supported ? null : IdentityApiHelper.CreateValidationProblem("RecoveryCodesUnavailable", "This store does not support recovery codes.");
    }

    private async Task<IResult> CreateFactorResponseAsync(SignInManager<TUser> signInManager, TUser user, bool enabled, bool forgetMachine,
        FactorChangeResult? change)
    {
        var userManager = signInManager.UserManager;
        var key = change?.SharedKey;
        if (!enabled && change == null)
        {
            var provision = await IdentityMfaPolicy.GetOrCreateAuthenticatorKeyAsync(HttpContext, signInManager, user);
            if (provision.Result.Errors.Any(error => error.Code == IdentityAuthenticatorSetup.ProvisioningUnavailable))
                return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
            if (!provision.Result.Succeeded) return IdentityApiHelper.CreateValidationProblem(provision.Result);
            key = provision.Key;
        }

        var recoveryCodesLeft = change?.RecoveryCodesLeft ??
            (userManager.SupportsUserTwoFactorRecoveryCodes ? await userManager.CountRecoveryCodesAsync(user) : 0);
        return TypedResults.Ok(new TwoFactorResponse
        {
            SharedKey = enabled ? string.Empty : key ?? string.Empty,
            RecoveryCodes = change?.RecoveryCodes,
            RecoveryCodesLeft = recoveryCodesLeft,
            IsTwoFactorEnabled = enabled,
            IsMachineRemembered = !forgetMachine && await signInManager.IsTwoFactorClientRememberedAsync(user)
        });
    }

    private async Task CompleteRemovalAsync(SignInManager<TUser> signInManager, TUser user, bool resetKey, bool wasEnabled)
    {
        var revokeCookie = wasEnabled && await ShouldSignOutApplicationCookieAsync();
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

        var changeEmail = !string.IsNullOrEmpty(infoRequest.NewEmail);
        var changePassword = !string.IsNullOrEmpty(infoRequest.NewPassword);
        if (changeEmail && !IdentityApiHelper.IsValidAccountEmail(infoRequest.NewEmail!, userManager.Options))
            return IdentityApiHelper.CreateValidationProblem(IdentityResult.Failed(userManager.ErrorDescriber.InvalidEmail(infoRequest.NewEmail!)));
        if ((changeEmail || changePassword) && await VerifyPasswordAsync(signInManager, user, infoRequest) is { } error)
            return error;

        using var reservation = changeEmail ? IdentityEmailDelivery.ReserveRegistration(HttpContext) : null;
        if (reservation?.Admission == IdentityEmailAdmission.QueueUnavailable)
            return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var sendChange = reservation is { Suppressed: false } && await CanSendEmailChangeAsync(infoRequest.NewEmail!);
        if (changePassword)
        {
            var result = await userManager.ChangePasswordAsync(user, infoRequest.OldPassword!, infoRequest.NewPassword!);
            if (!result.Succeeded) return IdentityApiHelper.CreateValidationProblem(result);
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation,
                "completed", "password_changed", LogLevel.Information, HttpContext);
        }
        if (sendChange)
            await QueueEmailChangeAsync(signInManager, user, infoRequest.NewEmail!);

        return TypedResults.Ok(await IdentityApiHelper.CreateInfoResponseAsync(user, userManager));
    }

    private async Task<ValidationProblem?> VerifyPasswordAsync(SignInManager<TUser> manager, TUser user, InfoRequest request)
    {
        if (string.IsNullOrEmpty(request.OldPassword))
            return IdentityApiHelper.CreateValidationProblem("OldPasswordRequired", "Enter your current password to make this change.");
        const int limit = IdentityPasswordRecovery.MaxNewPasswordLength;
        if (request.OldPassword.Length > limit || request.NewPassword is { Length: > limit })
            return IdentityApiHelper.CreateValidationProblem("PasswordTooLong", $"Passwords must be at most {limit} characters.");

        var verified = await manager.CheckPasswordSignInAsync(user, request.OldPassword, lockoutOnFailure: true);
        if (verified.Succeeded) return null;
        await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "rejected", "account_update_denied", LogLevel.Warning, HttpContext);
        return IdentityApiHelper.CreateValidationProblem("PasswordMismatch", "Unable to verify your current password. Check it or try again later.");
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
                .TryEnqueue<TUser>(HttpContext, address, EmailEndpoint, id, stamp, out var suppressed) && !suppressed;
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
