using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Settings;

namespace Sample.Hosted.Identity;

public sealed class SampleSignInManager(UserManager<SampleUser> users, IHttpContextAccessor accessor,
    IUserClaimsPrincipalFactory<SampleUser> factory, IOptions<IdentityOptions> options,
    ILogger<DrnSignInManager<SampleUser>> logger, IAuthenticationSchemeProvider schemes, IUserConfirmation<SampleUser> confirmation,
    AuthenticationClaimConfig claims, IdentityConfig config, IUserAdminRepository admins)
    : DrnSignInManager<SampleUser>(users, accessor, factory, options, logger, schemes, confirmation, claims)
{
    protected override async Task OnTwoFactorSignInVerifiedAsync(SampleUser user)
    {
        if (config.IsInitialAdminEmail(user.Email) && await UserManager.IsEmailConfirmedAsync(user) &&
            await CanSignInAsync(user) && !await UserManager.IsLockedOutAsync(user))
            await admins.GrantInitialSystemAdminAsync(user);
    }
}
