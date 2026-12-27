using System.Collections.Frozen;
using System.Security.Claims;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth.MFA;

namespace DRN.Framework.Hosting.Auth.Policies;

public sealed record MfaRequirement : IAuthorizationRequirement;

[Singleton<IAuthorizationHandler>(RegistrationMode.Add)]
public class RequireMfaHandler(AuthenticationClaimConfig? claimConfig = null, MfaExemptionOptions? exemptionOptions = null)
    : AuthorizationHandler<MfaRequirement>
{
    private readonly AuthenticationClaimConfig _claimConfig = claimConfig ?? AuthenticationClaimConfig.Default;
    private readonly MfaExemptionOptions _exemptionOptions = exemptionOptions ?? MfaExemptionOptions.Empty;

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, MfaRequirement requirement)
    {
        if (MfaPolicyProof.IsSatisfied(context.Resource as HttpContext, context.User, _claimConfig, _exemptionOptions))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

/// <summary>Eligible schemes; only schemes selected by the endpoint policy can supply exemption evidence.</summary>
public class MfaExemptionConfig
{
    [Sensitive(false, Justification = "Configured authentication scheme names.")]
    public IReadOnlyList<string> ExemptAuthSchemes { get; init; } = [];
}

[Singleton<MfaExemptionOptions>]
public class MfaExemptionOptions
{
    internal static readonly MfaExemptionOptions Empty = new();

    [Sensitive(false, Justification = "Configured authentication scheme names.")]
    public FrozenSet<string> ExemptAuthSchemes { get; private set; } = FrozenSet<string>.Empty;

    internal void MapFromConfig(MfaExemptionConfig config)
    {
        if (ReferenceEquals(this, Empty))
            throw new InvalidOperationException("Cannot mutate MfaExemptionOptions.Empty.");
        ExemptAuthSchemes = config.ExemptAuthSchemes.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>Enforces completed MFA using the selected principal and policy-bound exemption evidence.</summary>
/// <remarks>
/// MFA delivery phases (addressed means implementation/test coverage exists, not that tests were executed):
/// Phase 1:
/// - ADDRESSED MFA-04 renewal: preserve original account-bound auth_time in cookies and bearer refresh.
/// - ADDRESSED MFA-06 result-handler auditing: correlated challenge, forbid and effective exemption events.
/// - MFA-01: Fresh authenticator proof and single-use verification implemented. Runtime acceptance pending.
/// Phase 2:
/// - ADDRESSED MFA-02: revocation contract documented with controlled-clock coverage in MfaRevocationTests.
/// - ADDRESSED MFA-04 assurance: opt-in MfaPrincipal.IsRecent/IsPhishingResistant; existing Mfa policy unchanged.
/// - MFA-06: HostingLogEvents (7404-7408) and ScopeEvent helpers support identity audits.
///   Sign-in, lockout, factor, recovery and revocation operations emit audits only where they call the hooks.
///   IdentityScopedLoggerProvider captures manager event metadata separately.
/// Remaining work:
/// - TODO(MFA-01): Verify replay, lockout, persistence failures and client behavior across both hosts before release.
/// - TODO(MFA-03): Add audited administrative recovery with attempt limits and single-use credentials.
///   Prioritize replacing a lost authenticator. Saved codes grant sign-in only.
///   Send out-of-band notifications for factor changes.
/// - TODO(MFA-05): Passkey enrollment/authentication, verified user verification and downgrade-resistant recovery (hook into HostingLogEvents).
/// - TODO(MFA-07): Provider-specific trusted OIDC mappings, evidence issuance and interoperability tests.
/// </remarks>
public static class MfaAuthorization
{
    public static bool IsMfaEnforced(AuthorizationOptions options) => options.DefaultPolicy.Requirements.Any(r => r is MfaRequirement);

    internal static bool IsPolicyMfaExempt(AuthorizationPolicy policy) =>
        policy.Requirements.Any(requirement => requirement is MfaExemptRequirement);

    public static bool IsMfaSatisfied(ClaimsPrincipal? user, AuthenticationClaimConfig claimConfig, MfaExemptionOptions exemptionOptions,
        string? authenticatedExemptionScheme, ClaimsPrincipal? exemptionPrincipal)
    {
        if (user == null) return false;
        return MfaPrincipal.IsCompleted(user, claimConfig, out var eligible) ||
               eligible && MatchesExemption(user, claimConfig, exemptionOptions, authenticatedExemptionScheme, exemptionPrincipal);
    }

    internal static bool MatchesExemption(ClaimsPrincipal user, AuthenticationClaimConfig claimConfig,
        MfaExemptionOptions exemptionOptions, string? authenticatedExemptionScheme, ClaimsPrincipal? exemptionPrincipal)
    {
        if (string.IsNullOrWhiteSpace(authenticatedExemptionScheme) ||
            !exemptionOptions.ExemptAuthSchemes.Contains(authenticatedExemptionScheme) ||
            exemptionPrincipal == null || MfaPrincipal.IsRestricted(exemptionPrincipal))
            return false;

        return user.Identities.Any(identity => exemptionPrincipal.Identities.Any(proof =>
            MfaPrincipal.MatchesIdentity(identity, proof, claimConfig)));
    }
}
