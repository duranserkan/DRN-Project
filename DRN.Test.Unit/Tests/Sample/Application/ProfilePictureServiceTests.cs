using System.Buffers.Binary;
using System.IO.Hashing;
using DRN.Framework.Utils.Validators;
using QRCoder;
using Sample.Application.Services.SampleIdentity;
using Sample.Domain.SampleIdentity.ProfilePictures;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Unit.Tests.Sample.Application;

public class ProfilePictureServiceTests
{
    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task CreateProfilePictureAsync_Should_Save_Only_The_Processed_Image_For_The_Owner(bool png)
    {
        var repository = Substitute.For<IProfilePictureRepository>();
        var service = new ProfilePictureService(repository);
        var user = new SampleUser { Id = Guid.NewGuid().ToString("N") };
        byte[] bytes;
        if (png)
        {
            var image = PngByteQRCodeHelper.GetQRCode("profile", QRCodeGenerator.ECCLevel.Q, 2, true);
            // Insert a valid tEXt chunk immediately before IEND.
            var text = "tEXtComment\0private"u8;
            Span<byte> crc = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32.HashToUInt32(text));
            bytes = [.. image.AsSpan(..^12), 0, 0, 0, (byte)(text.Length - 4), .. text, .. crc, .. image.AsSpan(^12..)];
        }
        else
        {
            var image = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Data", "100.jpeg"));
            bytes = [0xFF, 0xD8, 0xFF, 0xFE, 0, 9, .. "private"u8, .. image.AsSpan(2)];
        }
        using var stream = new MemoryStream(bytes);
        ProfilePicture? saved = null;
        repository.UpdateProfilePictureAsync(Arg.Do<ProfilePicture>(picture => saved = picture), user).Returns(Task.CompletedTask);

        var status = await service.CreateProfilePictureAsync(user, stream);

        status.Should().Be(ImageUploadStatus.Success);
        await repository.Received(1).UpdateProfilePictureAsync(Arg.Any<ProfilePicture>(), user);
        Assert.NotNull(saved);
        saved.UserId.Should().Be(user.Id);
        saved.ImageData.Length.Should().BeInRange(1, ProfilePicturePolicy.MaxFileSize);
        saved.ImageData.AsSpan().IndexOf("private"u8).Should().Be(-1);
        ImageUploadProcessor.GetContentType(saved.ImageData).Should().Be(png ? "image/png" : "image/jpeg");
    }

    [Theory]
    [DataInlineUnit(0, ImageUploadStatus.InvalidImage)]
    [DataInlineUnit(100 * 1024, ImageUploadStatus.InvalidImage)]
    [DataInlineUnit(100 * 1024 + 1, ImageUploadStatus.TooLarge)]
    public async Task CreateProfilePictureAsync_Should_Never_Save_Rejected_Content(int length, ImageUploadStatus expected)
    {
        var repository = Substitute.For<IProfilePictureRepository>();
        var service = new ProfilePictureService(repository);
        using var stream = new MemoryStream(new byte[length]);

        var status = await service.CreateProfilePictureAsync(new SampleUser(), stream);

        status.Should().Be(expected);
        await repository.DidNotReceive().UpdateProfilePictureAsync(Arg.Any<ProfilePicture>(), Arg.Any<SampleUser>());
    }

    [Fact]
    public async Task CreateProfilePictureAsync_Should_Honor_Cancellation_Before_Reading_Or_Saving()
    {
        var repository = Substitute.For<IProfilePictureRepository>();
        var service = new ProfilePictureService(repository);
        using var stream = new MemoryStream();

        var upload = () => service.CreateProfilePictureAsync(new SampleUser(), stream, new CancellationToken(true));

        await upload.Should().ThrowAsync<OperationCanceledException>();
        await repository.DidNotReceive().UpdateProfilePictureAsync(Arg.Any<ProfilePicture>(), Arg.Any<SampleUser>());
    }
}
