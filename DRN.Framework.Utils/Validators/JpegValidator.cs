using DRN.Framework.Utils.Data.Serialization;

namespace DRN.Framework.Utils.Validators;

public static class JpegValidator
{
    public const long DefaultMaxJpegSize = 10 * 1024 * 1024; // 10MB default safety limit for JPEG validation
    private const string InvalidJpegMessage = "JPEG image data is invalid.";
    private const string InvalidMaxLengthMessage = "Maximum length must be greater than or equal to zero.";
    private const byte MarkerPrefix = 0xFF;
    private const byte StuffedMarker = 0x00;
    private const byte StartOfImage = 0xD8;
    private const byte EndOfImage = 0xD9;
    private const byte StartOfScan = 0xDA;

    public static bool IsValid(ReadOnlySpan<byte> imageData)
        => IsValid(imageData, DefaultMaxJpegSize);

    public static bool IsValid(ReadOnlySpan<byte> imageData, long maxLength)
        => TryGetValidImageLength(imageData, maxLength, out var imageLength)
           && HasOnlyTrailingPadding(imageData[imageLength..]);

    public static async ValueTask<bool> IsValidAsync(Stream imageStream, long maxLength = DefaultMaxJpegSize,
        CancellationToken cancellationToken = default)
    {
        var result = await ValidateAsync(imageStream, maxLength, cancellationToken);
        return result.IsValid;
    }

    public static JpegValidationResult Validate(byte[] imageData, long maxLength = DefaultMaxJpegSize)
    {
        ArgumentNullException.ThrowIfNull(imageData);

        if (maxLength < 0)
            return JpegValidationResult.Invalid(InvalidMaxLengthMessage, JpegValidationErrorReason.InvalidMaxLength);

        if (imageData.Length > maxLength)
            return JpegValidationResult.Invalid(
                $"JPEG image data exceeds the maximum allowed length of {maxLength:N0} bytes.",
                JpegValidationErrorReason.MaxLengthExceeded);

        // Return only the structurally validated JPEG stream; post-EOI bytes are not persisted.
        return TryGetValidImageLength(imageData, maxLength, out var imageLength)
            ? JpegValidationResult.Valid(NormalizeImageData(imageData, imageLength))
            : JpegValidationResult.Invalid(InvalidJpegMessage);
    }

    public static async ValueTask<JpegValidationResult> ValidateAsync(Stream imageStream, long maxLength = DefaultMaxJpegSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(imageStream);

        if (maxLength < 0)
            return JpegValidationResult.Invalid(InvalidMaxLengthMessage, JpegValidationErrorReason.InvalidMaxLength);

        try
        {
            var imageData = await imageStream.ToArrayAsync(maxLength, cancellationToken);
            return Validate(imageData, maxLength);
        }
        catch (ValidationException exception)
        {
            return JpegValidationResult.Invalid(exception.Message, JpegValidationErrorReason.MaxLengthExceeded);
        }
    }

    internal static bool TryGetValidImageLength(ReadOnlySpan<byte> imageData, long maxLength, out int imageLength)
    {
        imageLength = 0;
        if (maxLength < 0 || imageData.Length > maxLength || imageData.Length < 4
            || imageData[0] != MarkerPrefix || imageData[1] != StartOfImage)
            return false;

        var index = 2;
        var hasScan = false;
        ReadOnlySpan<byte> frame = default;
        byte frameMarker = 0;

        while (TryReadSegment(imageData, ref index, out var marker, out var segment))
        {
            switch (marker)
            {
                case EndOfImage:
                    if (!hasScan)
                        return false;
                    imageLength = index;
                    return true;
                case StartOfScan:
                    if (!TryReadScan(imageData, ref index, frame, frameMarker, segment))
                        return false;
                    hasScan = true;
                    break;
                case var _ when IsStartOfFrame(marker):
                    if (!HasValidFrameHeader(segment))
                        return false;
                    frame = segment;
                    frameMarker = marker;
                    break;
            }
        }

        return false;
    }

    private static bool TryReadScan(ReadOnlySpan<byte> imageData, ref int index, ReadOnlySpan<byte> frame,
        byte frameMarker, ReadOnlySpan<byte> scan)
    {
        if (frame.IsEmpty || !HasValidScanHeader(scan, frame[5]) || !TrySkipScanData(imageData, ref index, out var entropyBytes))
            return false;

        var huffmanDcScan = frameMarker is 0xC0 or 0xC1 || (frameMarker == 0xC2 && scan[^3] == 0);
        return !huffmanDcScan || HasEnoughDcBits(frame, scan, entropyBytes);
    }

    private static byte[] NormalizeImageData(byte[] imageData, int imageLength)
        => imageLength == imageData.Length ? imageData : imageData[..imageLength];

    // ITU T.81 F.1 and G.1. Every Huffman DC scan needs at least one bit per 8x8 block.
    // This catches impossibly short scans even when a tolerant decoder fills in missing pixels at EOI.
    private static bool HasEnoughDcBits(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> scan, int entropyBytes)
    {
        var width = (frame[3] << 8) | frame[4];
        var height = (frame[1] << 8) | frame[2];
        var maxX = 0;
        var maxY = 0;
        for (var i = 7; i < frame.Length; i += 3)
        {
            maxX = Math.Max(maxX, frame[i] >> 4);
            maxY = Math.Max(maxY, frame[i] & 15);
        }

        long blocks = 0;
        for (var i = 0; i < scan[0]; i++)
        {
            var component = 6;
            while (component < frame.Length && frame[component] != scan[1 + i * 2])
                component += 3;
            if (component >= frame.Length)
                return false;

            var x = frame[component + 1] >> 4;
            var y = frame[component + 1] & 15;
            if (x == 0 || y == 0)
                return false;

            // Ignore padding blocks. This lower bound also applies to non-interleaved scans.
            var columns = (width * x + 8 * maxX - 1) / (8 * maxX);
            var rows = (height * y + 8 * maxY - 1) / (8 * maxY);
            blocks += (long)columns * rows;
        }

        return blocks <= (long)entropyBytes * 8;
    }

    private static bool TryReadMarker(ReadOnlySpan<byte> imageData, ref int index, out byte marker)
    {
        marker = 0;
        if (index >= imageData.Length || imageData[index] != MarkerPrefix)
            return false;

        while (index < imageData.Length && imageData[index] == MarkerPrefix)
            index++;

        if (index >= imageData.Length)
            return false;

        marker = imageData[index++];
        return marker != StuffedMarker;
    }

    private static bool TryReadSegment(ReadOnlySpan<byte> imageData, scoped ref int index, out byte marker,
        out ReadOnlySpan<byte> segment)
    {
        segment = default;
        if (!TryReadMarker(imageData, ref index, out marker) || marker == StartOfImage || IsRestartMarker(marker))
            return false;
        if (marker is EndOfImage or 0x01)
            return true;

        if (imageData.Length - index < 2)
            return false;

        var length = (imageData[index] << 8) | imageData[index + 1];
        if (length < 2 || length > imageData.Length - index)
            return false;

        segment = imageData.Slice(index + 2, length - 2);
        index += length;
        return true;
    }

    private static bool TrySkipScanData(ReadOnlySpan<byte> imageData, ref int index, out int entropyBytes)
    {
        entropyBytes = 0;
        while (index < imageData.Length)
        {
            if (imageData[index++] != MarkerPrefix)
            {
                entropyBytes++;
                continue;
            }

            var markerStart = index - 1;
            while (index < imageData.Length && imageData[index] == MarkerPrefix)
                index++;

            if (index >= imageData.Length)
                return false;

            var marker = imageData[index];
            if (marker == StuffedMarker || IsRestartMarker(marker))
            {
                if (marker == StuffedMarker)
                    entropyBytes++;
                index++;
                continue;
            }

            index = markerStart;
            return entropyBytes > 0;
        }

        return false;
    }

    private static bool IsRestartMarker(byte marker)
        => marker is >= 0xD0 and <= 0xD7;

    private static bool IsStartOfFrame(byte marker)
        => marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7
            or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF;

    private static bool HasValidFrameHeader(ReadOnlySpan<byte> segment)
    {
        if (segment.Length < 6)
            return false;

        var precision = segment[0];
        var height = (segment[1] << 8) | segment[2];
        var width = (segment[3] << 8) | segment[4];
        var componentCount = segment[5];

        return precision > 0
               && height > 0
               && width > 0
               && componentCount is >= 1 and <= 4
               && segment.Length == 6 + componentCount * 3;
    }

    private static bool HasValidScanHeader(ReadOnlySpan<byte> segment, byte frameComponentCount)
    {
        if (segment.Length < 4)
            return false;

        var scanComponentCount = segment[0];
        return scanComponentCount is >= 1 and <= 4
               && scanComponentCount <= frameComponentCount
               && segment.Length == 4 + scanComponentCount * 2;
    }

    private static bool HasOnlyTrailingPadding(ReadOnlySpan<byte> imageData)
    {
        foreach (var item in imageData)
            if (item != 0)
                return false;

        return true;
    }
}

public sealed record JpegValidationResult
{
    private JpegValidationResult(bool isValid, byte[] imageData, string errorMessage, JpegValidationErrorReason errorReason)
    {
        IsValid = isValid;
        ImageData = imageData;
        ErrorMessage = errorMessage;
        ErrorReason = errorReason;
    }

    public bool IsValid { get; }
    public byte[] ImageData { get; }
    public string ErrorMessage { get; }
    public JpegValidationErrorReason ErrorReason { get; }

    public static JpegValidationResult Valid(byte[] imageData)
    {
        ArgumentNullException.ThrowIfNull(imageData);

        return new JpegValidationResult(true, imageData, string.Empty, JpegValidationErrorReason.None);
    }

    public static JpegValidationResult Invalid(
        string errorMessage,
        JpegValidationErrorReason errorReason = JpegValidationErrorReason.InvalidJpeg)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorMessage);

        return new JpegValidationResult(false, [], errorMessage, errorReason);
    }
}

public enum JpegValidationErrorReason
{
    None = 0,
    InvalidJpeg = 1,
    MaxLengthExceeded = 2,
    InvalidMaxLength = 3
}
