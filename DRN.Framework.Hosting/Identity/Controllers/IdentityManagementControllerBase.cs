// This file is licensed to you under the MIT license.

using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Extensions;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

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
[IdentityRequest]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public abstract class IdentityManagementControllerBase<TUser> : ControllerBase
    where TUser : class
{
    private SignInManager<TUser> SignInManager => HttpContext.RequestServices.GetRequiredService<SignInManager<TUser>>();

    private AuthenticationClaimConfig ClaimConfig => HttpContext.RequestServices.GetRequiredService<AuthenticationClaimConfig>();

    [Sensitive(false, Justification = "Email confirmation endpoint descriptor.")]
    public abstract ApiEndpoint EmailEndpoint { get; }

    [HttpGet(nameof(GetAntiforgeryToken))]
    [Authorize(IdentityMfaPolicy.BrowserEnrollment)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(AntiforgeryTokenResponse), StatusCodes.Status200OK)]
    public virtual IResult GetAntiforgeryToken()
    {
        if (!Request.HasAllowedOrigin())
            return TypedResults.StatusCode(StatusCodes.Status403Forbidden);

        var tokens = HttpContext.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(HttpContext);
        if (string.IsNullOrEmpty(tokens.HeaderName) || string.IsNullOrEmpty(tokens.RequestToken))
            ScopeContext.Problem.Configuration("Cookie-authenticated management requests require an antiforgery header and request token.");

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
            return IdentityApiHelper.CreateValidationProblem(ModelState);

        return await IdentityTwoFactorApi.ManageAsync(HttpContext, SignInManager, ClaimConfig, tfaRequest, DisableTwoFactorAsync);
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

        return await store.ApplyStagedAsync(user, async () =>
        {
            await store.SetAuthenticatorKeyAsync(user, userManager.GenerateNewAuthenticatorKey(), HttpContext.RequestAborted);
            await store.ReplaceCodesAsync(user, [], HttpContext.RequestAborted);
            HttpContext.RequestAborted.ThrowIfCancellationRequested();
            return await userManager.SetTwoFactorEnabledAsync(user, false);
        });
    }

    [HttpGet(nameof(GetInfo))]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(InfoResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual async Task<IResult> GetInfo()
    {
        var userManager = SignInManager.UserManager;
        if (await IdentityMfaPolicy.GetAccountAsync(userManager, User, ClaimConfig) is not { } user)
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
            return IdentityApiHelper.CreateValidationProblem(ModelState);

        var signInManager = SignInManager;
        var userManager = signInManager.UserManager;
        if (await IdentityMfaPolicy.GetAccountAsync(userManager, User, ClaimConfig) is not { } user)
            return TypedResults.NotFound();

        if (await ValidateAccountChangeAsync(signInManager, user, infoRequest) is { } error)
            return error;

        var email = string.IsNullOrEmpty(infoRequest.NewEmail) ? null : infoRequest.NewEmail;
        using var reservation = email == null ? null : IdentityEmailDelivery.ReserveRegistration(HttpContext);
        if (reservation?.Admission == IdentityEmailAdmission.QueueUnavailable)
            return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var emailSuppressed = email != null && (reservation!.Suppressed || !await CanSendEmailChangeAsync(email));

        if (!string.IsNullOrEmpty(infoRequest.NewPassword))
        {
            var result = await userManager.ChangePasswordAsync(user, infoRequest.OldPassword!, infoRequest.NewPassword);
            if (!result.Succeeded) return IdentityApiHelper.CreateValidationProblem(result);
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation,
                "completed", "password_changed", LogLevel.Information, HttpContext);
        }
        if (emailSuppressed)
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation,
                "suppressed", "email_change_suppressed", LogLevel.Information, HttpContext);
        else if (email != null)
            await QueueEmailChangeAsync(signInManager, user, email);

        return TypedResults.Ok(await IdentityApiHelper.CreateInfoResponseAsync(user, userManager));
    }

    private async Task<ValidationProblem?> ValidateAccountChangeAsync(SignInManager<TUser> manager, TUser user, InfoRequest request)
    {
        if (string.IsNullOrEmpty(request.NewEmail) && string.IsNullOrEmpty(request.NewPassword)) return null;
        if (!string.IsNullOrEmpty(request.NewEmail) && !IdentityApiHelper.IsValidAccountEmail(request.NewEmail, manager.UserManager.Options))
            return IdentityApiHelper.CreateValidationProblem(IdentityResult.Failed(manager.UserManager.ErrorDescriber.InvalidEmail(request.NewEmail)));

        if (string.IsNullOrEmpty(request.OldPassword))
            return IdentityApiHelper.CreateValidationProblem("OldPasswordRequired", "Enter your current password to make this change.");
        const int limit = IdentityPasswordRecovery.MaxNewPasswordLength;
        if (request.OldPassword.Length > limit || request.NewPassword is { Length: > limit })
            return IdentityApiHelper.CreateValidationProblem(IdentityPasswordRecovery.PasswordTooLongCode,
                IdentityPasswordRecovery.PasswordTooLongMessage);

        // ChangePasswordAsync verifies the password but does not count failures toward lockout.
        var verified = await manager.CheckPasswordSignInAsync(user, request.OldPassword, lockoutOnFailure: true);
        if (verified.Succeeded) return null;
        await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "rejected", "account_update_denied", LogLevel.Warning, HttpContext);
        return IdentityApiHelper.CreateValidationProblem("PasswordMismatch", "Unable to verify your current password. Check it or try again later.");
    }

    private async Task QueueEmailChangeAsync(SignInManager<TUser> manager, TUser user, string address)
    {
        var users = manager.UserManager;
        var suppressed = false;
        string? failure = null;
        try
        {
            var id = await users.GetUserIdAsync(user);
            var stamp = users.SupportsUserSecurityStamp ? await users.GetSecurityStampAsync(user) : null;
            var queue = HttpContext.RequestServices.GetRequiredService<RegistrationEmailQueue>();
            if (!queue.TryEnqueue<TUser>(HttpContext, address, EmailEndpoint, id, stamp, out suppressed))
                failure = "QueueRejected";
        }
        catch (Exception ex) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            // A password change may already have committed. Exception messages can contain the address.
            failure = ex.GetType().Name;
        }

        if (failure != null)
        {
            RegistrationEmailQueue.LogAdmission(HttpContext, failure, failed: true);
            await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation,
                "failed", "email_change_dispatch_failed", LogLevel.Warning, HttpContext);
            return;
        }
        await manager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation,
            suppressed ? "suppressed" : "initiated", suppressed ? "email_change_suppressed" : "email_change_requested",
            LogLevel.Information, HttpContext);
    }

    protected virtual Task<bool> CanSendEmailChangeAsync(string address) => Task.FromResult(true);
}
