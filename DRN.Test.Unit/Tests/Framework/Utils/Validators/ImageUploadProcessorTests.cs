using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Validators;
using SkiaSharp;

namespace DRN.Test.Unit.Tests.Framework.Utils.Validators;

public class ImageUploadProcessorTests
{
    private static readonly ImageUploadLimits Limits = new(100 * 1024, 2048, 16 * 1024 * 1024);

    [Fact]
    public void Upload_Result_Should_Classify_Image_Bytes_As_Personal()
    {
        var property = typeof(ImageUploadResult).GetProperty(nameof(ImageUploadResult.ImageData))!;
        property.IsDefined(typeof(PersonalAttribute)).Should().BeTrue();
    }

    [Fact]
    public async Task ProcessAsync_Should_Reencode_Jpeg_Without_Trailing_Content_And_Restore_Position()
    {
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Data", "100.jpeg"));
        using var stream = new MemoryStream([0, .. jpeg, .. "private data"u8]) { Position = 1 };

        var result = await ImageUploadProcessor.ProcessAsync(stream, Limits);

        stream.Position.Should().Be(1);
        result.Status.Should().Be(ImageUploadStatus.Success);
        result.ImageData.Should().EndWith(new byte[] { 0xFF, 0xD9 });
        result.ImageData.Should().NotEqual(jpeg);
        ImageUploadProcessor.GetContentType(result.ImageData).Should().Be("image/jpeg");
        var exactOutput = new ImageUploadLimits(jpeg.Length, 640, Limits.MaxPixelBytes, result.ImageData.Length);
        ImageUploadProcessor.Process(jpeg, exactOutput).Status.Should().Be(ImageUploadStatus.Success);
        var tooSmall = new ImageUploadLimits(jpeg.Length, 640, Limits.MaxPixelBytes, result.ImageData.Length - 1);
        ImageUploadProcessor.Process(jpeg, tooSmall).Status.Should().Be(ImageUploadStatus.TooLarge);
        using var decoded = SKBitmap.Decode(result.ImageData);
        Assert.NotNull(decoded);
        decoded.Width.Should().Be(640);
        decoded.Height.Should().Be(640);
    }

    [Theory]
    [DataInlineUnit(1, 32, 96, 160, 224)]
    [DataInlineUnit(2, 96, 32, 224, 160)]
    [DataInlineUnit(3, 224, 160, 96, 32)]
    [DataInlineUnit(4, 160, 224, 32, 96)]
    [DataInlineUnit(5, 32, 160, 96, 224)]
    [DataInlineUnit(6, 160, 32, 224, 96)]
    [DataInlineUnit(7, 224, 96, 160, 32)]
    [DataInlineUnit(8, 96, 224, 32, 160)]
    public void Process_Should_Apply_Jpeg_Orientation_Before_Removing_Metadata(
        int orientation, int topLeft, int topRight, int bottomLeft, int bottomRight)
    {
        using var bitmap = new SKBitmap(64, 32);
        bitmap.Erase(new SKColor(32, 32, 32), new SKRectI(0, 0, 32, 16));
        bitmap.Erase(new SKColor(96, 96, 96), new SKRectI(32, 0, 64, 16));
        bitmap.Erase(new SKColor(160, 160, 160), new SKRectI(0, 16, 32, 32));
        bitmap.Erase(new SKColor(224, 224, 224), new SKRectI(32, 16, 64, 32));
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        Assert.NotNull(encoded);
        // Little-endian EXIF with one orientation tag.
        byte[] rotated =
        [
            0xFF, 0xD8, 0xFF, 0xE1, 0, 34, .. "Exif\0\0II"u8, 42, 0, 8, 0, 0, 0,
            1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0, 0, 0, 0, 0, .. encoded.AsSpan()[2..]
        ];

        var result = ImageUploadProcessor.Process(rotated, Limits);

        result.Status.Should().Be(ImageUploadStatus.Success);
        result.ImageData.AsSpan().IndexOf("Exif"u8).Should().Be(-1);
        using var decoded = SKBitmap.Decode(result.ImageData);
        Assert.NotNull(decoded);
        decoded.Width.Should().Be(orientation >= 5 ? 32 : 64);
        decoded.Height.Should().Be(orientation >= 5 ? 64 : 32);
        // Allow rounding from two JPEG encodes. Sample inside each quadrant, away from block edges.
        Assert.InRange((int)decoded.GetPixel(7, 7).Red, topLeft - 4, topLeft + 4);
        Assert.InRange((int)decoded.GetPixel(decoded.Width - 8, 7).Red, topRight - 4, topRight + 4);
        Assert.InRange((int)decoded.GetPixel(7, decoded.Height - 8).Red, bottomLeft - 4, bottomLeft + 4);
        Assert.InRange((int)decoded.GetPixel(decoded.Width - 8, decoded.Height - 8).Red, bottomRight - 4, bottomRight + 4);
    }

    [Theory]
    [DataInlineUnit(0, ImageUploadStatus.Success)]
    [DataInlineUnit(1, ImageUploadStatus.TooLarge)]
    public async Task ProcessAsync_Should_Bound_NonSeekable_Input_And_Leave_It_Open(int excess, ImageUploadStatus expected)
    {
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Data", "100.jpeg"));
        using var stream = new NonSeekableStream(jpeg);
        var limits = new ImageUploadLimits(jpeg.Length - excess, 2048, Limits.MaxPixelBytes, Limits.MaxOutputBytes);

        var result = await ImageUploadProcessor.ProcessAsync(stream, limits);

        result.Status.Should().Be(expected);
        stream.CanRead.Should().BeTrue();
        stream.ReadByte().Should().Be(-1);
    }

    [Fact]
    public async Task ProcessAsync_Should_Treat_A_Position_Past_End_As_Empty_And_Keep_The_Position()
    {
        using var stream = new MemoryStream([1]) { Position = 2 };

        var result = await ImageUploadProcessor.ProcessAsync(stream, Limits);

        result.Status.Should().Be(ImageUploadStatus.InvalidImage);
        stream.Position.Should().Be(2);
        stream.CanRead.Should().BeTrue();
    }

    [Fact]
    public async Task ProcessAsync_Should_Propagate_Cancellation_During_Read_And_Restore_Position()
    {
        using var cancellation = new CancellationTokenSource();
        using var stream = new CancelDuringReadStream(cancellation) { Position = 1 };

        var process = async () => await ImageUploadProcessor.ProcessAsync(stream, Limits, cancellation.Token);

        await process.Should().ThrowAsync<OperationCanceledException>();
        stream.Position.Should().Be(1);
        stream.CanRead.Should().BeTrue();
    }

    [Fact]
    public void Process_Should_Keep_Png_Transparency_And_Enforce_Separate_Output_And_Pixel_Budgets()
    {
        using var bitmap = new SKBitmap(2, 1);
        bitmap.Erase(SKColors.Transparent);
        bitmap.SetPixel(1, 0, new SKColor(255, 0, 0, 128));
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        Assert.NotNull(png);
        var data = png.AsSpan();

        var result = ImageUploadProcessor.Process(data, new ImageUploadLimits(data.Length, 2, 8, 1024));

        result.Status.Should().Be(ImageUploadStatus.Success);
        ImageUploadProcessor.GetContentType(result.ImageData).Should().Be("image/png");
        using var decoded = SKBitmap.Decode(result.ImageData);
        Assert.NotNull(decoded);
        decoded.GetPixel(0, 0).Alpha.Should().Be(0);
        decoded.GetPixel(1, 0).Alpha.Should().Be(128);
        var exactOutput = new ImageUploadLimits(data.Length, 2, 8, result.ImageData.Length);
        ImageUploadProcessor.Process(data, exactOutput).Status.Should().Be(ImageUploadStatus.Success);
        ImageUploadProcessor.Process(result.ImageData, Limits).Status.Should().Be(ImageUploadStatus.Success);
        var overPixels = ImageUploadProcessor.Process(data, new ImageUploadLimits(1024, 2, 7));
        overPixels.Status.Should().Be(ImageUploadStatus.DimensionsExceeded);
        var overOutput = ImageUploadProcessor.Process(data, new ImageUploadLimits(1024, 2, 8, result.ImageData.Length - 1));
        overOutput.Status.Should().Be(ImageUploadStatus.TooLarge);
        overOutput.ImageData.Should().BeEmpty();
    }

    [Fact]
    public async Task Process_Should_Reject_Incomplete_Or_Over_Budget_Jpeg()
    {
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Data", "100.jpeg"));
        ImageUploadProcessor.Process(jpeg.AsSpan(0, jpeg.Length - 2), Limits).Status.Should().Be(ImageUploadStatus.InvalidImage);
        ImageUploadProcessor.Process(jpeg, new ImageUploadLimits(jpeg.Length, 639, Limits.MaxPixelBytes))
            .Status.Should().Be(ImageUploadStatus.DimensionsExceeded);
        ImageUploadProcessor.Process(jpeg, new ImageUploadLimits(jpeg.Length - 1, 640, Limits.MaxPixelBytes))
            .Status.Should().Be(ImageUploadStatus.TooLarge);
    }

    [Fact]
    public void Process_Should_Not_Trust_An_Image_Signature_Alone()
    {
        ImageUploadProcessor.Process([0xFF, 0xD8, 0xFF], Limits).Status.Should().Be(ImageUploadStatus.InvalidImage);
        ImageUploadProcessor.Process([137, 80, 78, 71, 13, 10, 26, 10], Limits).Status.Should().Be(ImageUploadStatus.InvalidImage);
        ImageUploadProcessor.Process("GIF89a"u8, Limits).Status.Should().Be(ImageUploadStatus.InvalidImage);
        ImageUploadProcessor.GetContentType("GIF89a"u8).Should().BeNull();
    }

    [Theory]
    [DataInlineUnit(0, 1, 4, 1)]
    [DataInlineUnit(1, 0, 4, 1)]
    [DataInlineUnit(1, 1, 3, 1)]
    [DataInlineUnit(1, 1, 4, 0)]
    public void Limits_Should_Reject_Impossible_Budgets(int fileSize, int dimension, int decodedBytes, int outputBytes)
    {
        var create = () => new ImageUploadLimits(fileSize, dimension, decodedBytes, outputBytes);
        create.Should().ThrowExactly<ArgumentOutOfRangeException>();
    }

    private sealed class NonSeekableStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
    }

    private sealed class CancelDuringReadStream(CancellationTokenSource cancellation) : MemoryStream(new byte[8])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = Read(buffer.Span[..1]);
            cancellation.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(count);
        }
    }
}
