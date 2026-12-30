using DRN.Framework.Utils.Validators;

namespace DRN.Test.Unit.Tests.Framework.Utils.Validators;

public class JpegValidatorTests
{
    [Fact]
    public async Task Byte_Validation_Should_Accept_Valid_Jpeg()
    {
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Data", "100.jpeg"));

        JpegValidator.IsValid(jpeg).Should().BeTrue();
        JpegValidator.IsValid(jpeg, jpeg.Length).Should().BeTrue();

        var result = JpegValidator.Validate(jpeg, jpeg.Length);

        result.IsValid.Should().BeTrue();
        result.ImageData.Should().Equal(jpeg);
        result.ErrorMessage.Should().BeEmpty();
        result.ErrorReason.Should().Be(JpegValidationErrorReason.None);
    }

    [Fact]
    public async Task Stream_Validation_Should_Accept_Valid_Jpeg()
    {
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Data", "100.jpeg"));
        using var booleanStream = new MemoryStream(jpeg);
        var isValid = await JpegValidator.IsValidAsync(booleanStream, jpeg.Length);
        isValid.Should().BeTrue();

        using var stream = new MemoryStream(jpeg);

        var result = await JpegValidator.ValidateAsync(stream, jpeg.Length);

        result.IsValid.Should().BeTrue();
        result.ImageData.Should().Equal(jpeg);
        result.ErrorMessage.Should().BeEmpty();
        result.ErrorReason.Should().Be(JpegValidationErrorReason.None);
    }

    [Fact]
    public async Task Validate_Should_Strip_Trailing_Data_After_End_Of_Image()
    {
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Data", "100.jpeg"));
        var jpegWithTrailingData = jpeg.Concat(new byte[] { 0x00, 0x00, 0x4D, 0x45, 0x54, 0x41 }).ToArray();

        var result = JpegValidator.Validate(jpegWithTrailingData, jpegWithTrailingData.Length);

        result.IsValid.Should().BeTrue();
        result.ImageData.Should().Equal(jpeg);
        result.ErrorMessage.Should().BeEmpty();
        result.ErrorReason.Should().Be(JpegValidationErrorReason.None);
    }

    [Fact]
    public async Task IsValid_Should_Accept_Zero_Padding_After_End_Of_Image()
    {
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Data", "100.jpeg"));
        var jpegWithPadding = jpeg.Concat(new byte[] { 0x00, 0x00, 0x00 }).ToArray();

        JpegValidator.IsValid(jpegWithPadding, jpegWithPadding.Length).Should().BeTrue();
    }

    [Fact]
    public async Task IsValid_Should_Reject_NonPadding_Trailing_Data_After_End_Of_Image()
    {
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Data", "100.jpeg"));
        var jpegWithTrailingData = jpeg.Concat(new byte[] { 0x4D, 0x45, 0x54, 0x41 }).ToArray();

        JpegValidator.IsValid(jpegWithTrailingData, jpegWithTrailingData.Length).Should().BeFalse();
    }

    [Fact]
    public async Task ValidateAsync_Should_Return_Invalid_Result_For_Invalid_Jpeg_Stream()
    {
        var pngPayload = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x00 };
        using var stream = new MemoryStream(pngPayload);

        var result = await JpegValidator.ValidateAsync(stream, pngPayload.Length);

        result.IsValid.Should().BeFalse();
        result.ImageData.Should().BeEmpty();
        result.ErrorMessage.Should().NotBeEmpty();
        result.ErrorReason.Should().Be(JpegValidationErrorReason.InvalidJpeg);
    }

    [Fact]
    public async Task Stream_Validation_Should_Reject_Valid_Jpeg_Over_MaxLength()
    {
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Data", "100.jpeg"));
        using var booleanStream = new MemoryStream(jpeg);

        var isValid = await JpegValidator.IsValidAsync(booleanStream, jpeg.Length - 1);

        isValid.Should().BeFalse();
        using var stream = new MemoryStream(jpeg);

        var result = await JpegValidator.ValidateAsync(stream, jpeg.Length - 1);

        result.IsValid.Should().BeFalse();
        result.ImageData.Should().BeEmpty();
        result.ErrorMessage.Should().Contain("maximum");
        result.ErrorReason.Should().Be(JpegValidationErrorReason.MaxLengthExceeded);
    }

    [Fact]
    public async Task Byte_Validation_Should_Reject_Valid_Jpeg_Over_MaxLength()
    {
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Data", "100.jpeg"));

        JpegValidator.IsValid(jpeg, jpeg.Length - 1).Should().BeFalse();
        var result = JpegValidator.Validate(jpeg, jpeg.Length - 1);

        result.IsValid.Should().BeFalse();
        result.ImageData.Should().BeEmpty();
        result.ErrorMessage.Should().Contain("maximum");
        result.ErrorReason.Should().Be(JpegValidationErrorReason.MaxLengthExceeded);
    }

    [Fact]
    public async Task Byte_Validation_Should_Reject_Negative_MaxLength()
    {
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Data", "100.jpeg"));

        JpegValidator.IsValid(jpeg, -1).Should().BeFalse();
        var result = JpegValidator.Validate(jpeg, -1);

        result.IsValid.Should().BeFalse();
        result.ImageData.Should().BeEmpty();
        result.ErrorReason.Should().Be(JpegValidationErrorReason.InvalidMaxLength);
    }

    [Fact]
    public void IsValid_Should_Reject_NonJpeg_Payload()
    {
        var pngPayload = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x00 };

        JpegValidator.IsValid(pngPayload).Should().BeFalse();
    }

    [Fact]
    public void IsValid_Should_Reject_Truncated_Jpeg_Payload()
    {
        var truncatedJpeg = new byte[] { 0xFF, 0xD8, 0xFF };

        JpegValidator.IsValid(truncatedJpeg).Should().BeFalse();
    }

    [Fact]
    public async Task Upload_Should_Reject_An_Incomplete_First_Scan_Even_With_An_End_Marker()
    {
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Data", "100.jpeg"));
        // This fixture starts with an interleaved DC scan for a 640x640 progressive image.
        var scan = jpeg.AsSpan().IndexOf(new byte[] { 0xFF, 0xDA, 0, 12, 3 });
        scan.Should().BePositive();
        byte[] incomplete = [.. jpeg.AsSpan(0, scan + 14 + 32), 0xFF, 0xD9];

        JpegValidator.IsValid(incomplete).Should().BeFalse();
        var result = ImageUploadProcessor.Process(incomplete, new ImageUploadLimits(jpeg.Length, 640, 640 * 640 * 4));
        result.Status.Should().Be(ImageUploadStatus.InvalidImage);
        result.ImageData.Should().BeEmpty();
    }

    [Fact]
    public void Structural_Check_Should_Count_Stuffed_Bytes_And_Exclude_Restart_Markers()
    {
        // Nine blocks need at least nine bits in a one-component progressive DC scan.
        byte[] prefix =
        [
            0xFF, 0xD8, 0xFF, 0xC2, 0, 11, 8, 0, 8, 0, 72, 1, 1, 0x11, 0,
            0xFF, 0xDA, 0, 8, 1, 1, 0, 0, 0, 0
        ];

        JpegValidator.IsValid([.. prefix, 0xFF, 0, 0xFF, 0xD0, 0xFF, 0xD9]).Should().BeFalse();
        JpegValidator.IsValid([.. prefix, 0xFF, 0, 0x42, 0xFF, 0xD9]).Should().BeTrue();
    }

    [Fact]
    public void Validate_Should_Reject_Scan_Before_Start_Of_Frame()
    {
        byte[] jpeg = [
            0xFF, 0xD8,                                     // SOI
            0xFF, 0xDA, 0x00, 0x08, 1, 1, 0, 0, 63, 0,    // One-component scan header
            0x42,                                           // Entropy data
            0xFF, 0xD9                                      // EOI
        ];

        JpegValidator.Validate(jpeg).ErrorReason.Should().Be(JpegValidationErrorReason.InvalidJpeg);
    }

    [Fact]
    public void IsValid_Should_Reject_MarkerOnly_Jpeg_Payload()
    {
        var markerOnlyJpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0xFF, 0xD9 };

        JpegValidator.IsValid(markerOnlyJpeg).Should().BeFalse();
    }
}
