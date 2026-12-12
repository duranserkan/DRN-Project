using DRN.Framework.Hosting.Identity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Settings;

namespace Sample.Hosted.Identity;

public sealed class SampleSignInManager(DrnSignInManagerServices<SampleUser> services, ILogger<SampleSignInManager> logger,
    IdentityConfig config, IUserAdminRepository admins) : DrnSignInManager<SampleUser>(services, logger)
{
    protected override async Task OnTwoFactorSignInVerifiedAsync(SampleUser user)
    {
        if (!config.IsInitialAdminEmail(user.Email))
            return;

        var isEmailConfirmed = await UserManager.IsEmailConfirmedAsync(user);
        if (!isEmailConfirmed)
            return;

        var canSignIn = await CanSignInAsync(user);
        if (!canSignIn)
            return;

        var isLockedOut = await UserManager.IsLockedOutAsync(user);
        if (isLockedOut)
            return;

        await admins.GrantInitialSystemAdminAsync(user, Context.RequestAborted);
    }
}
