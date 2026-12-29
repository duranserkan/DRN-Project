using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Infra.Databases.SampleIdentity.Repositories;

namespace Sample.Hosted.Identity;

[Scoped<IConfirmedEmailTicketValidator<SampleUser>>(RegistrationMode.Add)]
public sealed class InitialAdminTicketValidator(IUserAdminRepository admins, IHttpContextAccessor? accessor = null)
    : CookieUserTicketValidator<SampleUser>(UserClaims.InitialAdminCredentialGeneration)
{
    protected override async ValueTask<CookieUserCheck<SampleUser>?> CheckCookieUserAsync(UserManager<SampleUser> users,
        string userId, string? value, CancellationToken cancellationToken)
    {
        if (admins is not UserAdminRepository repository || repository.GetType() != typeof(UserAdminRepository) ||
            repository.CheckCookieUserAsync(users, userId, value, cancellationToken) is not { } lookup)
            return null;

        var check = await lookup;
        return new CookieUserCheck<SampleUser>(check.User, check.IsCurrent);
    }

    protected override Task<bool> IsValueCurrentAsync(SampleUser user, string? value) =>
        admins.IsCredentialCurrentAsync(user, value, accessor?.HttpContext?.RequestAborted ?? default);
}
