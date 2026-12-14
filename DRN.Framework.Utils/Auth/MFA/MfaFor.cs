using DRN.Framework.Utils.Scope;
using Microsoft.Extensions.DependencyInjection;

namespace DRN.Framework.Utils.Auth.MFA;

public static class MfaFor
{
    public static bool MfaInProgress => MfaPrincipal.HasScopedState(ScopeContext.User, MfaClaimValues.MfaInProgress);
    public static bool MfaSetupRequired => MfaPrincipal.HasScopedState(ScopeContext.User, MfaClaimValues.MfaSetupRequired);

    private static AuthenticationClaimConfig Claims =>
        ScopeContext.Services.GetService<AuthenticationClaimConfig>() ?? AuthenticationClaimConfig.Default;

    public static bool MfaCompleted => MfaPrincipal.IsCompleted(ScopeContext.User, Claims, out _);

    public static bool MfaRenewalRequired
    {
        get
        {
            var user = ScopeContext.User;
            if (!user.Authenticated || user.HasExemptionScheme || user.AuthenticationMethod != null) return false;
            return !MfaPrincipal.IsCompleted(user, Claims, out var eligible) && eligible;
        }
    }
}
