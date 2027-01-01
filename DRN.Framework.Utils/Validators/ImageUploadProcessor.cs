using System.Net.Mime;
using System.Runtime.ExceptionServices;
using DRN.Framework.Utils.Data.Serialization;
using SkiaSharp;

namespace DRN.Framework.Utils.Validators;

/// <summary>Validates and re-encodes one bounded JPEG or static PNG in its original format.</summary>
public static class ImageUploadProcessor
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static ReadOnlySpan<byte> JpegSignature => [0xFF, 0xD8, 0xFF];

    /// <summary>Identifies previously validated data by signature only. Returns null for an unknown signature.</summary>
    public static string? GetContentType(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(JpegSignature)) return MediaTypeNames.Image.Jpeg;
        if (data.StartsWith(PngSignature)) return MediaTypeNames.Image.Png;
        return null;
    }

    /// <summary>Reads from the current position. Leaves the stream open and restores a seekable stream's position.</summary>
    public static async ValueTask<ImageUploadResult> ProcessAsync(Stream stream, ImageUploadLimits limits,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(limits);
        cancellationToken.ThrowIfCancellationRequested();
        BinaryData input;
        try
        {
            input = await stream.ToBinaryDataAsync(limits.MaxFileSize, cancellationToken);
        }
        catch (ValidationException)
        {
            return new ImageUploadResult(ImageUploadStatus.TooLarge);
        }
        catch (EndOfStreamException)
        {
            return new ImageUploadResult(ImageUploadStatus.InvalidImage);
        }

        return Process(input.ToMemory().Span, limits, cancellationToken);
    }

    public static ImageUploadResult Process(ReadOnlySpan<byte> data, ImageUploadLimits limits,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(limits);
        cancellationToken.ThrowIfCancellationRequested();
        if (data.Length > limits.MaxFileSize)
            return new ImageUploadResult(ImageUploadStatus.TooLarge);

        switch (GetContentType(data))
        {
            case MediaTypeNames.Image.Jpeg:
                if (!JpegValidator.TryGetValidImageLength(data, limits.MaxFileSize, out var length))
                    return new ImageUploadResult(ImageUploadStatus.InvalidImage);
                return Reencode(data[..length], SKEncodedImageFormat.Jpeg, limits, cancellationToken);
            case MediaTypeNames.Image.Png:
                var status = PngUploadGuard.Validate(data, limits, cancellationToken);
                if (status != ImageUploadStatus.Success)
                    return new ImageUploadResult(status);
                return Reencode(data, SKEncodedImageFormat.Png, limits, cancellationToken);
            default:
                return new ImageUploadResult(ImageUploadStatus.InvalidImage);
        }
    }

    private static ImageUploadResult Reencode(ReadOnlySpan<byte> data, SKEncodedImageFormat format,
        ImageUploadLimits limits, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var colorSpace = SKColorSpace.CreateSrgb();
        using var bitmap = new SKBitmap();
        SKEncodedOrigin origin;
        // Release the compressed copy and decoder workspace before allocating an orientation buffer.
        using (var input = SKData.CreateCopy(data))
        using (var codec = SKCodec.Create(input))
        {
            if (codec == null || codec.EncodedFormat != format)
                return new ImageUploadResult(ImageUploadStatus.InvalidImage);

            var source = codec.Info;
            if (!limits.AllowsDimensions(source.Width, source.Height))
                return new ImageUploadResult(ImageUploadStatus.DimensionsExceeded);

            cancellationToken.ThrowIfCancellationRequested();
            var alpha = source.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul;
            var info = new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888, alpha, colorSpace);
            if (!bitmap.TryAllocPixels(info))
                return new ImageUploadResult(ImageUploadStatus.ProcessingFailed);

            // SKBitmap.Decode can also return a bitmap for incomplete input.
            var decoded = codec.GetPixels(info, bitmap.GetPixels());
            if (decoded != SKCodecResult.Success)
                return new ImageUploadResult(decoded is SKCodecResult.InternalError or SKCodecResult.InvalidParameters
                    or SKCodecResult.InvalidScale or SKCodecResult.CouldNotRewind
                    ? ImageUploadStatus.ProcessingFailed
                    : ImageUploadStatus.InvalidImage);

            origin = codec.EncodedOrigin;
        }

        cancellationToken.ThrowIfCancellationRequested();
        bitmap.SetImmutable();
        using var output = new MemoryStream();
        using var sink = new BoundedImageStream(output, limits.MaxOutputBytes, cancellationToken);
        var encoded = Encode(bitmap, format, origin, sink);
        if (sink.WriteError != null)
            ExceptionDispatchInfo.Throw(sink.WriteError);

        cancellationToken.ThrowIfCancellationRequested();
        if (sink.ExceededLimit)
            return new ImageUploadResult(ImageUploadStatus.TooLarge);
        if (!encoded || output.Length == 0)
            return new ImageUploadResult(ImageUploadStatus.ProcessingFailed);

        return new ImageUploadResult(output.ToArray());
    }

    private static bool Encode(SKBitmap bitmap, SKEncodedImageFormat format, SKEncodedOrigin origin, SKWStream sink)
    {
        var quality = format == SKEncodedImageFormat.Jpeg ? 90 : 100;
        if (origin == SKEncodedOrigin.TopLeft)
            return bitmap.Encode(sink, format, quality);

        // Apply EXIF orientation before discarding the upload's metadata.
        var swapAxes = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var width = swapAxes ? bitmap.Height : bitmap.Width;
        var height = swapAxes ? bitmap.Width : bitmap.Height;
        using var oriented = new SKBitmap();
        if (!oriented.TryAllocPixels(bitmap.Info.WithSize(width, height)))
            return false;

        using var canvas = new SKCanvas(oriented);
        canvas.Clear(SKColors.Transparent);
        canvas.Translate(width / 2f, height / 2f);
        if (swapAxes)
            canvas.RotateDegrees(90);
        if (origin is SKEncodedOrigin.TopRight or SKEncodedOrigin.BottomRight
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom)
            canvas.Scale(-1, 1);
        if (origin is SKEncodedOrigin.BottomLeft or SKEncodedOrigin.BottomRight
            or SKEncodedOrigin.LeftTop or SKEncodedOrigin.LeftBottom)
            canvas.Scale(1, -1);
        canvas.DrawBitmap(bitmap, -bitmap.Width / 2f, -bitmap.Height / 2f, SKSamplingOptions.Default, null);
        return oriented.Encode(sink, format, quality);
    }

    private sealed class BoundedImageStream(MemoryStream output, int remaining, CancellationToken cancellationToken)
        : SKManagedWStream(output)
    {
        public bool ExceededLimit { get; private set; }
        public Exception? WriteError { get; private set; }

        protected override bool OnWrite(nint buffer, nint size)
        {
            // Never unwind through the native encoder. Propagate errors and cancellation after it returns.
            if (ExceededLimit || WriteError != null || cancellationToken.IsCancellationRequested)
                return false;
            if (size < 0 || size > remaining)
            {
                ExceededLimit = true;
                return false;
            }

            remaining -= (int)size;
            try
            {
                return base.OnWrite(buffer, size);
            }
            catch (Exception exception)
            {
                WriteError = exception;
                return false;
            }
        }
    }
}
