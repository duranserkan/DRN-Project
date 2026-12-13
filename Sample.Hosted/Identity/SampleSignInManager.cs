using DRN.Framework.Hosting.Identity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Settings;

namespace Sample.Hosted.Identity;

public sealed class SampleSignInManager(DrnSignInManagerServices<SampleUser> services, ILogger<SampleSignInManager> logger,
    IdentityConfig config, IUserAdminRepository admins) : DrnSignInManager<SampleUser>(services, logger)
{
    protected override async Task OnTwoFactorSignInVerifiedAsync(SampleUser user)
    {
        // Sample requires confirmed email through AddDrnIdentity. Recheck eligibility after the factor commits.
        if (!config.IsInitialAdminEmail(user.Email) || !await CanSignInAsync(user) || await UserManager.IsLockedOutAsync(user))
            return;

        await admins.GrantInitialSystemAdminAsync(user, Context.RequestAborted);
    }
}
