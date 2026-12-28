using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Hosted.Identity;

[Scoped<IConfirmedEmailTicketValidator<SampleUser>>(RegistrationMode.Add)]
public sealed class InitialAdminTicketValidator(IUserAdminRepository admins, IHttpContextAccessor? accessor = null)
    : ClaimValueTicketValidator<SampleUser>(UserClaims.InitialAdminCredentialGeneration)
{
    protected override Task<bool> IsValueCurrentAsync(SampleUser user, string? value) =>
        admins.IsCredentialCurrentAsync(user, value, accessor?.HttpContext?.RequestAborted ?? default);
}
