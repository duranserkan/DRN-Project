using DRN.Framework.SharedKernel;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using Sample.Domain.SampleIdentity.Users;
using Sample.Domain.SampleIdentity.ProfilePictures;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Infra.Databases.SampleIdentity.Repositories;

[Scoped<IProfilePictureRepository>]
public class ProfilePictureRepository(SampleIdentityContext context, IUserClaimRepository claimRepository) : IProfilePictureRepository
{
    public async Task UpdateProfilePictureAsync(ProfilePicture picture, SampleUser user)
    {
        var result = await context.UpdateUserAsync(user, UserUpdate.ProfilePicture, async () =>
        {
            var existing = await GetProfilePictureAsync(picture.UserId);
            if (existing == null) context.ProfilePictures.Add(picture);
            else existing.UpdateImageData(picture.ImageData);
            await context.SaveChangesAsync();
            return await claimRepository.UpdateProfilePictureVersionClaimAsync(user, existing?.Version ?? picture.Version);
        }, CancellationToken.None);
        if (result.Succeeded) return;

        var details = string.Join("; ", result.Errors.Select(error => error.Description));
        throw ExceptionFor.Validation(string.IsNullOrWhiteSpace(details)
            ? "Failed to update the profile-picture version claim."
            : $"Failed to update the profile-picture version claim: {details}");
    }

    public Task<ProfilePicture?> GetProfilePictureAsync(string userId) =>
        context.ProfilePictures.FirstOrDefaultAsync(p => p.UserId == userId);
}
