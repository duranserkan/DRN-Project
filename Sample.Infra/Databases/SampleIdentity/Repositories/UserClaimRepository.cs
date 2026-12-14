using System.Security.Claims;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Infra.Databases.SampleIdentity.Repositories;

[Scoped<IUserClaimRepository>]
public class UserClaimRepository(UserManager<SampleUser> userManager) : IUserClaimRepository
{
    public Task<IdentityResult> UpdateProfilePictureVersionClaimAsync(SampleUser user, byte version) =>
        UpdateClaimAsync(user, UserClaims.PPVersion, version.ToString());

    public Task<IdentityResult> UpdateSlimUiClaimAsync(SampleUser user, bool slimUi) =>
        UpdateClaimAsync(user, UserClaims.SlimUI, slimUi.ToString());

    private async Task<IdentityResult> UpdateClaimAsync(SampleUser user, string claimType, string claimValue)
    {
        var claims = await userManager.GetClaimsAsync(user);
        var existingClaim = claims.FirstOrDefault(c => c.Type == claimType);
        if (existingClaim != null)
        {
            if (string.Equals(existingClaim.Value, claimValue, StringComparison.Ordinal))
                return IdentityResult.Success;

            return await userManager.ReplaceClaimAsync(user, existingClaim, new Claim(claimType, claimValue));
        }

        return await userManager.AddClaimAsync(user, new Claim(claimType, claimValue));
    }
}
