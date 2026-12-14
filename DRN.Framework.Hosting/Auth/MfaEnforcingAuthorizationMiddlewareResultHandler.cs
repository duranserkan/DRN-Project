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
    private readonly MfaExemptionOptions _exemptionOptions = exemptionOptions ?? MfaExemptionOptions.Empty;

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
            proofs = FilterProofsBySchemes(proofs, schemes);
            MfaPolicyProof.SetSelected(context, proofs);
        }

        scopedUser?.SetUser(context.User);
        if (_mfaNotEnforced && (scopedUser == null || proofs.Count != 1)) return MfaDecision.Required;

        var decision = MfaPolicyProof.Evaluate(context, context.User, _claimConfig, _exemptionOptions, scopedUser);
        if (scopedUser != null && proofs.Count == 1 && decision != MfaDecision.Required)
        {
            var proof = proofs[0];
            if (decision == MfaDecision.SchemeExempt || MfaAuthorization.MatchesExemption(context.User, _claimConfig,
                    _exemptionOptions, proof.Scheme, proof.Principal))
                scopedUser.SetExemption(proof.Scheme, proof.Principal);
        }
        return decision;
    }

    private static IReadOnlyList<SelectedMfaProof> FilterProofsBySchemes(
        IReadOnlyList<SelectedMfaProof> proofs, IReadOnlyList<string> schemes)
    {
        var allMatch = true;
        for (var i = 0; i < proofs.Count; i++)
        {
            if (!ContainsScheme(schemes, proofs[i].SelectedScheme))
            {
                allMatch = false;
                break;
            }
        }
        if (allMatch) return proofs;

        List<SelectedMfaProof>? filtered = null;
        for (var i = 0; i < proofs.Count; i++)
            if (ContainsScheme(schemes, proofs[i].SelectedScheme))
                (filtered ??= []).Add(proofs[i]);

        if (filtered == null) return [];
        return filtered;
    }

    private static bool ContainsScheme(IReadOnlyList<string> schemes, string selected)
    {
        for (var i = 0; i < schemes.Count; i++)
            if (string.Equals(schemes[i], selected, StringComparison.Ordinal))
                return true;
        return false;
    }

    private static bool IsMfaFailure(PolicyAuthorizationResult result)
    {
        var failure = result.AuthorizationFailure;
        if (failure == null)
            return false;

        var hasFailedRequirements = false;
        foreach (var requirement in failure.FailedRequirements)
        {
            hasFailedRequirements = true;
            if (requirement is not MfaRequirement)
                return false;
        }

        var hasFailureReasons = false;
        foreach (var reason in failure.FailureReasons)
        {
            hasFailureReasons = true;
            if (reason.Handler is not RequireMfaHandler)
                return false;
        }

        return hasFailedRequirements || hasFailureReasons;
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
        var requestAborted = context.RequestAborted;

        try
        {
            userId = scopedUser == null
                ? AuthAuditLogging.ExtractSubject(context.User, _claimConfig)
                : scopedUser.GetVerifiedSubjectId(_claimConfig);
        }
        catch (Exception error) when (IsCaptureFailure(error, requestAborted))
        {
            captureFailed = true;
        }

        try
        {
            scopedLog = context.Features.Get<IScopedLog>() ?? context.RequestServices.GetService<IScopedLog>();
            if (scopedLog != null)
                AuthAuditLogging.RecordScope(scopedLog, new ScopeEvent(eventId, outcome, reason), userId);
        }
        catch (Exception error) when (IsCaptureFailure(error, requestAborted))
        {
            captureFailed = true;
        }

        try
        {
            traceId = scopedLog?.TraceId;
            correlationId = scopedLog?.CorrelationId;
        }
        catch (Exception error) when (IsCaptureFailure(error, requestAborted))
        {
            captureFailed = true;
        }

        try
        {
            TryWriteAuditLog(context, scopedUser, eventId, outcome, reason, userId, traceId, correlationId);
        }
        catch (Exception error) when (IsCaptureFailure(error, requestAborted))
        {
            captureFailed = true;
        }
        finally
        {
            if (captureFailed && (scopedLog ?? AuthAuditLogging.TryGetScopedLog(context)) is { } log)
                AuthAuditLogging.TryMarkCaptureUnavailable(log, requestAborted);
        }
    }

    private static bool IsCaptureFailure(Exception error, CancellationToken requestAborted) =>
        error is not OperationCanceledException || !requestAborted.IsCancellationRequested;

    private static void TryWriteAuditLog(HttpContext context, ScopedUser? scopedUser, EventId eventId,
        string outcome, string reason, string? userId, string? traceId, string? correlationId)
    {
        var logger = context.RequestServices.GetService<ILogger<MfaEnforcingAuthorizationMiddlewareResultHandler>>();
        if (logger == null || !logger.IsEnabled(LogLevel.Information))
            return;

        var policyName = FormatPolicies(context.GetEndpoint());
        var scheme = scopedUser?.PrimaryIdentity?.AuthenticationType ?? AuthenticationFor.PrimaryIdentity(context.User)?.AuthenticationType;
        logger.LogInformation(eventId,
            "Authorization decision {EventOutcome} ({EventReason}) for {UserId} with {Scheme} on {Policy}, trace {TraceId}, correlation {CorrelationId}",
            outcome, reason, userId, scheme, policyName, traceId, correlationId);
    }

    private static string? FormatPolicies(Endpoint? endpoint)
    {
        if (endpoint == null) return null;
        var metadata = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
        string? first = null;
        List<string>? multiple = null;
        for (var i = 0; i < metadata.Count; i++)
        {
            var policy = metadata[i].Policy;
            if (string.IsNullOrWhiteSpace(policy)) continue;
            if (first == null)
                first = policy;
            else
            {
                multiple ??= [first];
                multiple.Add(policy);
            }
        }

        return multiple != null ? string.Join(",", multiple) : first;
    }
}
