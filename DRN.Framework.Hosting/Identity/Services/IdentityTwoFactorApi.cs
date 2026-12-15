using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity.Services;

internal static class IdentityTwoFactorApi
{
    internal static async Task<IResult> ManageAsync<TUser>(HttpContext http, SignInManager<TUser> signInManager,
        AuthenticationClaimConfig claims, TwoFactorRequest tfaRequest,
        Func<UserManager<TUser>, TUser, Task<IdentityResult>> disableTwoFactor) where TUser : class
    {
        var userManager = signInManager.UserManager;
        if (await IdentityMfaPolicy.GetAccountAsync(userManager, http.User, claims) is not { } user)
            return TypedResults.NotFound();

        if (!userManager.SupportsUserTwoFactor || !userManager.SupportsUserAuthenticatorKey)
            return IdentityApiHelper.CreateValidationProblem("AuthenticatorUnavailable", "This store does not support authenticator management.");
        var isTwoFactorEnabled = await userManager.GetTwoFactorEnabledAsync(user);
        var enforced = MfaAuthorization.IsMfaEnforced(http.RequestServices.GetRequiredService<IOptions<AuthorizationOptions>>().Value);
        if (!IdentityMfaPolicy.CanManage(http.User, isTwoFactorEnabled, enforced, claims))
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
                "failed", "authenticator_proof_required", LogLevel.Warning, http);
            return IdentityApiHelper.CreateValidationProblem("RequiresTwoFactor", "A new authenticator code is required.");
        }

        var result = change.HasValue
            ? await ApplyFactorChangeAsync(http, signInManager, user, claims, change.Value, tfaRequest.TwoFactorCode, disableTwoFactor)
            : null;
        if (result != null && GetFactorError(result) is { } error) return error;

        var transition = new FactorTransition(isTwoFactorEnabled, change);
        return await CompleteFactorRequestAsync(http, signInManager, user, claims, tfaRequest, transition, result);
    }

    private static async Task<FactorChangeResult> ApplyFactorChangeAsync<TUser>(HttpContext http, SignInManager<TUser> manager,
        TUser user, AuthenticationClaimConfig claims, FactorChange change, string? code,
        Func<UserManager<TUser>, TUser, Task<IdentityResult>> disableTwoFactor) where TUser : class
    {
        if (change == FactorChange.ResetSetup && manager.UserManager.SupportsUserSecurityStamp &&
            !await IdentityMfaPolicy.UsesBearerAsync(http))
            return await ResetSetupCookieAsync(http, manager, user, claims,
                MfaPrincipal.HasState(http.User, MfaClaimValues.MfaSetupRequired), disableTwoFactor);

        return await IdentityFactorProof.ApplyAsync(http, manager, user, code, change, disableTwoFactor);
    }

    private static async Task<FactorChangeResult> ResetSetupCookieAsync<TUser>(HttpContext http, SignInManager<TUser> manager,
        TUser user, AuthenticationClaimConfig claims, bool requiresSetupCookie,
        Func<UserManager<TUser>, TUser, Task<IdentityResult>> disableTwoFactor) where TUser : class
    {
        AuthenticationTicket? renewal = null;
        var result = await IdentityFactorProof.ApplyAsync(http, manager, user, null, FactorChange.ResetSetup, async (_, account) =>
        {
            var reset = await IdentityAuthenticatorSetup.ExecuteWithCookieRenewalAsync(
                http, manager, account, claims, requiresSetupCookie, disableTwoFactor);
            renewal = reset.Renewal;
            return reset.Result;
        });
        if (result.Status == FactorChangeStatus.Applied && renewal != null)
            await http.SignInAsync(renewal.AuthenticationScheme, renewal.Principal, renewal.Properties);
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

    private readonly record struct FactorTransition(bool WasEnabled, FactorChange? Change)
    {
        public bool Removing => Change is FactorChange.Remove or FactorChange.ResetSetup;
        public bool Enabled => Change.HasValue ? !Removing : WasEnabled;
    }

    private static async Task<IResult> CompleteFactorRequestAsync<TUser>(HttpContext http, SignInManager<TUser> signInManager,
        TUser user, AuthenticationClaimConfig claims, TwoFactorRequest tfaRequest,
        FactorTransition transition, FactorChangeResult? result) where TUser : class
    {
        // Do not revoke a client or its session on a failed verification or commit.
        if (transition.Removing)
            await CompleteRemovalAsync(http, signInManager, user, claims, tfaRequest.ResetSharedKey, transition.WasEnabled);
        var response = await CreateFactorResponseAsync(http, signInManager, user, transition.Enabled, tfaRequest.ForgetMachine, result);
        if (response is not Ok<TwoFactorResponse>) return response;
        if (tfaRequest.ForgetMachine)
        {
            await signInManager.ForgetTwoFactorClientAsync();
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged,
                "forgotten", "two_factor_client_forgotten", LogLevel.Information, http);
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

    private static async Task<IResult> CreateFactorResponseAsync<TUser>(HttpContext http, SignInManager<TUser> signInManager,
        TUser user, bool enabled, bool forgetMachine, FactorChangeResult? change) where TUser : class
    {
        var userManager = signInManager.UserManager;
        var key = change?.SharedKey;
        if (!enabled && change == null)
        {
            var provision = await IdentityMfaPolicy.GetOrCreateAuthenticatorKeyAsync(http, signInManager, user);
            if (IdentityApiHelper.HasErrorCode(provision.Result, IdentityAuthenticatorSetup.ProvisioningUnavailable))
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

    private static async Task CompleteRemovalAsync<TUser>(HttpContext http, SignInManager<TUser> signInManager,
        TUser user, AuthenticationClaimConfig claims, bool resetKey, bool wasEnabled) where TUser : class
    {
        var revokeCookie = wasEnabled && await ShouldSignOutApplicationCookieAsync(http, claims);
        if (revokeCookie)
        {
            await IdentityApplicationCookieEvents.SignOutApplicationLocallyAsync(http);
            DrnSignInManager<TUser>.ClearPrincipal(http);
        }

        await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged,
            resetKey ? "reset" : "disabled", resetKey ? "shared_key_reset" : "authenticator_disabled", LogLevel.Warning, http);
        if (revokeCookie)
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation,
                "forced", "two_factor_disabled_sign_out", LogLevel.Warning, http);
    }

    private static async Task<bool> ShouldSignOutApplicationCookieAsync(HttpContext http, AuthenticationClaimConfig claims)
    {
        if (http.RequestServices?.GetService<IAuthenticationService>() == null)
            return false;
        if (await IdentityMfaPolicy.UsesBearerAsync(http))
            return false;

        var cookie = await IdentityMfaPolicy.TryAuthenticateApplicationCookieAsync(http);
        return cookie is { Succeeded: true } &&
               SubjectClaims.SameAccount(IdentityMfaPolicy.AccountSubject(http.User, claims),
                   IdentityMfaPolicy.AccountSubject(cookie.Principal, claims));
    }
}
