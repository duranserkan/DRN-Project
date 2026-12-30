using DRN.Framework.Utils.DependencyInjection.Attributes;
using DRN.Framework.Utils.Validators;
using Sample.Domain.SampleIdentity.ProfilePictures;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Application.Services.SampleIdentity;

public interface IProfilePictureService
{
    Task<ImageUploadStatus> CreateProfilePictureAsync(SampleUser user, Stream pictureStream,
        CancellationToken cancellationToken = default);
}

public static class ProfilePicturePolicy
{
    public const int MaxFileSize = 100 * 1024;
    public const int MaxDimension = 2048;
    internal static ImageUploadLimits Limits { get; } = new(MaxFileSize, MaxDimension, maxPixelBytes: 16 * 1024 * 1024);
}

[Transient<IProfilePictureService>]
public class ProfilePictureService(IProfilePictureRepository repository) : IProfilePictureService
{
    public async Task<ImageUploadStatus> CreateProfilePictureAsync(SampleUser user, Stream pictureStream,
        CancellationToken cancellationToken = default)
    {
        var result = await ImageUploadProcessor.ProcessAsync(pictureStream, ProfilePicturePolicy.Limits, cancellationToken);
        if (result.Status != ImageUploadStatus.Success)
            return result.Status;

        cancellationToken.ThrowIfCancellationRequested();
        await repository.UpdateProfilePictureAsync(new ProfilePicture(user, result.ImageData), user);
        return ImageUploadStatus.Success;
    }
}
