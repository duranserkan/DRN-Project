using DRN.Framework.Utils.Scope;
using Microsoft.Extensions.DependencyInjection;

namespace DRN.Framework.Utils.Auth.MFA;

public static class MfaFor
{
    public static bool MfaInProgress => MfaPrincipal.HasState(ScopeContext.User.Principal, MfaClaimValues.MfaInProgress);
    public static bool MfaSetupRequired => MfaPrincipal.HasState(ScopeContext.User.Principal, MfaClaimValues.MfaSetupRequired);

    private static AuthenticationClaimConfig Claims =>
        ScopeContext.Services.GetService<AuthenticationClaimConfig>() ?? AuthenticationClaimConfig.Default;

    public static bool MfaCompleted => MfaPrincipal.IsCompleted(ScopeContext.User.Principal, Claims);

    public static bool MfaRenewalRequired
    {
        get
        {
            var user = ScopeContext.User;
            if (!user.Authenticated || user.HasExemptionScheme || user.AuthenticationMethod != null) return false;
            return !MfaPrincipal.IsCompleted(user.Principal, Claims, out var eligible) && eligible;
        }
    }
}
