using DRN.Framework.Utils.DependencyInjection.Attributes;
using DRN.Framework.Utils.Scope;
using DRN.Framework.Utils.Validators;
using Sample.Domain.SampleIdentity.ProfilePictures;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Application.Services.SampleIdentity;

public interface IProfilePictureService
{
    Task CreateProfilePictureAsync(SampleUser user, Stream pictureStream, long maxSize);
}

[Transient<IProfilePictureService>]
public class ProfilePictureService(IProfilePictureRepository repository) : IProfilePictureService
{
    private const string InvalidJpegMessage = "Profile picture must be a valid JPEG image.";
    private const string MaxSizeExceededMessage = "Profile picture exceeds the maximum allowed size.";
    private const string InvalidMaxSizeMessage = "Profile picture maximum size must be zero or greater.";

    public async Task CreateProfilePictureAsync(SampleUser user, Stream pictureStream, long maxSize)
    {
        var validation = await JpegValidator.ValidateAsync(pictureStream, maxSize);
        if (!validation.IsValid)
            ScopeContext.Problem.Validation(validation.ErrorReason switch
            {
                JpegValidationErrorReason.MaxLengthExceeded => MaxSizeExceededMessage,
                JpegValidationErrorReason.InvalidMaxLength => InvalidMaxSizeMessage,
                _ => InvalidJpegMessage
            });

        var profilePicture = new ProfilePicture(user, validation.ImageData);

        await repository.UpdateProfilePictureAsync(profilePicture, user);
    }
}
