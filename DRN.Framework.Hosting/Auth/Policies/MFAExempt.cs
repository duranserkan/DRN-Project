using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth.MFA;

namespace DRN.Framework.Hosting.Auth.Policies;

public class MfaExemptRequirement : IAuthorizationRequirement;

[Singleton<IAuthorizationHandler>(RegistrationMode.Add)]
public class MfaExemptHandler : AuthorizationHandler<MfaExemptRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, MfaExemptRequirement requirement)
    {
        if (requirement is not PendingMfaRequirement && MfaPrincipal.IsRestricted(context.User))
            context.Fail();
        else if (AuthenticationFor.IsAuthenticated(context.User))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}
