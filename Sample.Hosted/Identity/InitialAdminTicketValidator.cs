using System.Security.Claims;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Hosted.Identity;

[Scoped<IConfirmedEmailTicketValidator<SampleUser>>(RegistrationMode.Add)]
public sealed class InitialAdminTicketValidator(IUserAdminRepository admins, IHttpContextAccessor? accessor = null) : IConfirmedEmailTicketValidator<SampleUser>
{
    public Task<bool> IsCurrentAsync(SampleUser user, ClaimsPrincipal principal) =>
        admins.IsCredentialCurrentAsync(user, principal.FindFirst(UserClaims.InitialAdminCredentialGeneration)?.Value,
            accessor?.HttpContext?.RequestAborted ?? default);
}
