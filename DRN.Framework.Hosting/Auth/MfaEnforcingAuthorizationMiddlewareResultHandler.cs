using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Logging;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Auth;

[Singleton<IAuthorizationMiddlewareResultHandler>(tryAdd: false)]
public sealed class MfaEnforcingAuthorizationMiddlewareResultHandler(
    IOptions<AuthorizationOptions> authorizationOptions,
    AuthenticationClaimConfig? claimConfig = null,
    MfaExemptionOptions? exemptionOptions = null) : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _defaultHandler = new();
    private readonly bool _mfaNotEnforced = !MfaAuthorization.IsMfaEnforced(authorizationOptions.Value);
    private readonly AuthenticationClaimConfig _claimConfig = claimConfig ?? AuthenticationClaimConfig.Default;
    private readonly MfaExemptionOptions _exemptionOptions = exemptionOptions ?? new MfaExemptionOptions();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        await SynchronizePolicyProofsAsync(context, policy);

        if (!authorizeResult.Succeeded || _mfaNotEnforced || MfaAuthorization.IsPolicyMfaExempt(policy))
        {
            if (!_mfaNotEnforced)
            {
                if (!authorizeResult.Succeeded)
                {
                    var isMfaFailure = IsMfaFailure(authorizeResult);
                    Audit(context, authorizeResult, isMfaFailure ? "mfa_required" : "authorization");
                    if (isMfaFailure && authorizeResult.Forbidden &&
                        !MfaPolicyProof.IsSatisfied(context, context.User, _claimConfig, _exemptionOptions) &&
                        await TryHandleMfaChallengeAsync(context, policy, authorizeResult))
                        return;
                }
                else if (MfaAuthorization.IsPolicyMfaExempt(policy) && !MfaPrincipal.IsCompleted(context.User, _claimConfig))
                {
                    Audit(context, authorizeResult, "policy_exemption");
                }
            }
            await _defaultHandler.HandleAsync(next, context, policy, authorizeResult);
            return;
        }

        var result = authorizeResult;
        if (!MfaPolicyProof.IsSatisfied(context, context.User, _claimConfig, _exemptionOptions))
            result = AuthenticationFor.IsAuthenticated(context.User)
                ? PolicyAuthorizationResult.Forbid()
                : PolicyAuthorizationResult.Challenge();

        if (!result.Succeeded)
        {
            Audit(context, result, "mfa_required");
            if (result.Forbidden && await TryHandleMfaChallengeAsync(context, policy, result))
                return;
        }
        else if (!MfaPrincipal.IsCompleted(context.User, _claimConfig))
            Audit(context, result, "scheme_exemption");

        await _defaultHandler.HandleAsync(next, context, policy, result);
    }

    private static Task<bool> TryHandleMfaChallengeAsync(HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult result) =>
        context.RequestServices.GetService<IMfaChallengeHandler>() is { } handler
            ? handler.TryHandleChallengeAsync(context, policy, result)
            : Task.FromResult(false);

    private async Task SynchronizePolicyProofsAsync(HttpContext context, AuthorizationPolicy policy)
    {
        // Bind evidence to the evaluated policy before projecting it, including on exempt policies.
        var proofs = MfaPolicyProof.Get(context);
        if (proofs.Count > 0)
        {
            var schemes = await MfaPolicyProof.GetSchemesAsync(context, policy);
            proofs = proofs.Where(proof => schemes.Contains(proof.SelectedScheme, StringComparer.Ordinal)).ToArray();
            MfaPolicyProof.SetSelected(context, proofs);
        }

        if (context.RequestServices.GetService<IScopedUser>() is ScopedUser scopedUser)
        {
            scopedUser.SetUser(context.User);
            if (proofs.Count == 1 && MfaAuthorization.IsMfaSatisfied(context.User, _claimConfig, _exemptionOptions,
                    proofs[0].Proof.Scheme, proofs[0].Proof.Principal))
                scopedUser.SetExemption(proofs[0].Proof.Scheme, proofs[0].Proof.Principal);
        }
    }

    private static bool IsMfaFailure(PolicyAuthorizationResult result)
    {
        var failure = result.AuthorizationFailure;
        if (failure == null)
            return false;

        var hasFailedRequirements = failure.FailedRequirements.Any();
        var hasFailureReasons = failure.FailureReasons.Any();
        if (!hasFailedRequirements && !hasFailureReasons)
            return false;

        return (!hasFailedRequirements || failure.FailedRequirements.All(requirement => requirement is MfaRequirement)) &&
               (!hasFailureReasons || failure.FailureReasons.All(reason => reason.Handler is RequireMfaHandler));
    }

    private static void Audit(HttpContext context, PolicyAuthorizationResult result, string reason)
    {
        var logger = context.RequestServices.GetService<ILogger<MfaEnforcingAuthorizationMiddlewareResultHandler>>();
        var scopedLog = context.RequestServices.GetService<IScopedLog>();

        var eventId = HostingLogEvents.MfaAuthorizationExemption;
        var outcome = "exemption";
        if (result.Challenged)
        {
            eventId = HostingLogEvents.MfaAuthorizationChallenge;
            outcome = "challenge";
        }
        else if (result.Forbidden)
        {
            eventId = HostingLogEvents.MfaAuthorizationForbid;
            outcome = "forbid";
        }

        scopedLog?.WithEvent(new ScopeEvent(eventId, outcome, reason));
        if (logger?.IsEnabled(LogLevel.Information) != true)
            return;

        var traceId = scopedLog?.TraceId;
        var correlationId = scopedLog?.CorrelationId;
        logger.LogInformation(eventId, "Authorization decision {EventOutcome} ({EventReason}); trace {TraceId}; correlation {CorrelationId}",
            outcome, reason, traceId, correlationId);
    }
}
