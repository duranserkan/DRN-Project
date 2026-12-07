using DRN.Framework.Hosting.Identity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Settings;

namespace Sample.Hosted.Identity;

public sealed class SampleSignInManager(DrnSignInManagerServices<SampleUser> services, ILogger<SampleSignInManager> logger,
    IdentityConfig config, IUserAdminRepository admins) : DrnSignInManager<SampleUser>(services, logger)
{
    protected override async Task OnTwoFactorSignInVerifiedAsync(SampleUser user)
    {
        if (config.InitialSystemAdminEmail != null && config.IsInitialAdminEmail(await UserManager.GetEmailAsync(user)) &&
            await UserManager.IsEmailConfirmedAsync(user) &&
            await CanSignInAsync(user) && !await UserManager.IsLockedOutAsync(user))
            await admins.GrantInitialSystemAdminAsync(user, Context.RequestAborted);
    }
}
