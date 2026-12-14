using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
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
        var scopedUser = context.RequestServices.GetService<IScopedUser>() as ScopedUser;
        var decision = await SynchronizePolicyProofsAsync(context, policy, scopedUser);

        if (authorizeResult.Succeeded && PendingMfaHandler.Denies(context.User, policy.Requirements))
        {
            var denial = PolicyAuthorizationResult.Forbid();
            Audit(context, scopedUser, denial, "mfa_required");
            await _defaultHandler.HandleAsync(next, context, policy, denial);
            return;
        }

        if (_mfaNotEnforced)
        {
            await _defaultHandler.HandleAsync(next, context, policy, authorizeResult);
            return;
        }

        if (!authorizeResult.Succeeded)
        {
            var isMfaFailure = IsMfaFailure(authorizeResult);
            Audit(context, scopedUser, authorizeResult, isMfaFailure ? "mfa_required" : "authorization");
            if (isMfaFailure && authorizeResult.Forbidden &&
                decision == MfaDecision.Required &&
                await TryHandleMfaChallengeAsync(context, policy, authorizeResult))
                return;
        }
        else if (decision != MfaDecision.Completed && await EnforceMfaAsync(next, context, policy, authorizeResult, decision, scopedUser))
            return;

        await _defaultHandler.HandleAsync(next, context, policy, authorizeResult);
    }

    private async Task<bool> EnforceMfaAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy,
        PolicyAuthorizationResult success, MfaDecision decision, ScopedUser? scopedUser)
    {
        var exempt = MfaAuthorization.IsPolicyMfaExempt(policy);
        if (exempt || decision == MfaDecision.SchemeExempt)
        {
            Audit(context, scopedUser, success, exempt ? "policy_exemption" : "scheme_exemption");
            return false;
        }

        var denial = AuthenticationFor.IsAuthenticated(context.User)
            ? PolicyAuthorizationResult.Forbid()
            : PolicyAuthorizationResult.Challenge();
        Audit(context, scopedUser, denial, "mfa_required");
        if (!denial.Forbidden || !await TryHandleMfaChallengeAsync(context, policy, denial))
            await _defaultHandler.HandleAsync(next, context, policy, denial);
        return true;
    }

    private static Task<bool> TryHandleMfaChallengeAsync(HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult result) =>
        context.RequestServices.GetService<IMfaChallengeHandler>() is { } handler
            ? handler.TryHandleChallengeAsync(context, policy, result)
            : Task.FromResult(false);

    private async Task<MfaDecision> SynchronizePolicyProofsAsync(HttpContext context, AuthorizationPolicy policy, ScopedUser? scopedUser)
    {
        // Bind evidence to the evaluated policy before projecting it, including on exempt policies.
        var proofs = MfaPolicyProof.Get(context);
        if (proofs.Count > 0)
        {
            var schemes = await MfaPolicyProof.GetSchemesAsync(context, policy);
            proofs = proofs.Where(proof => schemes.Contains(proof.SelectedScheme, StringComparer.Ordinal)).ToArray();
            MfaPolicyProof.SetSelected(context, proofs);
        }

        scopedUser?.SetUser(context.User);
        if (_mfaNotEnforced && (scopedUser == null || proofs.Count != 1)) return MfaDecision.Required;

        var decision = MfaPolicyProof.Evaluate(context, context.User, _claimConfig, _exemptionOptions, scopedUser);
        if (scopedUser != null && proofs.Count == 1 && decision != MfaDecision.Required)
        {
            var proof = proofs[0].Proof;
            if (decision == MfaDecision.SchemeExempt || MfaAuthorization.MatchesExemption(context.User, _claimConfig,
                    _exemptionOptions, proof.Scheme, proof.Principal))
                scopedUser.SetExemption(proof.Scheme, proof.Principal);
        }
        return decision;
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

    private void Audit(HttpContext context, ScopedUser? scopedUser, PolicyAuthorizationResult result, string reason)
    {
        var (eventId, outcome) = result switch
        {
            { Challenged: true } => (HostingLogEvents.MfaAuthorizationChallenge, "challenge"),
            { Forbidden: true } => (HostingLogEvents.MfaAuthorizationForbid, "forbid"),
            _ => (HostingLogEvents.MfaAuthorizationExemption, "exemption")
        };

        IScopedLog? scopedLog = null;
        string? userId = null;
        string? traceId = null;
        string? correlationId = null;
        var captureFailed = false;
        bool IsCaptureFailure(Exception error) => error is not OperationCanceledException || !context.RequestAborted.IsCancellationRequested;

        try
        {
            userId = scopedUser == null
                ? AuthAuditLogging.ExtractSubject(context.User, _claimConfig)
                : scopedUser.GetVerifiedSubjectId(_claimConfig);
        }
        catch (Exception error) when (IsCaptureFailure(error))
        {
            captureFailed = true;
        }

        try
        {
            scopedLog = context.Features.Get<IScopedLog>() ?? context.RequestServices.GetService<IScopedLog>();
            if (scopedLog != null)
                AuthAuditLogging.RecordScope(scopedLog, new ScopeEvent(eventId, outcome, reason), userId);
        }
        catch (Exception error) when (IsCaptureFailure(error))
        {
            captureFailed = true;
        }

        try
        {
            traceId = scopedLog?.TraceId;
            correlationId = scopedLog?.CorrelationId;
        }
        catch (Exception error) when (IsCaptureFailure(error))
        {
            captureFailed = true;
        }

        try
        {
            var logger = context.RequestServices.GetService<ILogger<MfaEnforcingAuthorizationMiddlewareResultHandler>>();
            if (logger != null && logger.IsEnabled(LogLevel.Information))
            {
                var policies = context.GetEndpoint()?.Metadata.GetOrderedMetadata<IAuthorizeData>()
                    .Select(data => data.Policy).Where(name => !string.IsNullOrWhiteSpace(name));
                logger.LogInformation(eventId,
                    "Authorization decision {EventOutcome} ({EventReason}) for {UserId} with {Scheme} on {Policy}, trace {TraceId}, correlation {CorrelationId}",
                    outcome, reason, userId, context.User.Identity?.AuthenticationType,
                    policies == null ? null : string.Join(",", policies), traceId, correlationId);
            }
        }
        catch (Exception error) when (IsCaptureFailure(error))
        {
            captureFailed = true;
        }
        finally
        {
            if (captureFailed && (scopedLog ?? AuthAuditLogging.TryGetScopedLog(context)) is { } log)
                AuthAuditLogging.TryMarkCaptureUnavailable(log, context.RequestAborted);
        }
    }
}
