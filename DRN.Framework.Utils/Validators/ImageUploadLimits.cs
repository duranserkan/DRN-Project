namespace DRN.Framework.Utils.Validators;

/// <summary>Resource limits for one JPEG or PNG upload. Reuse an instance across requests.</summary>
public sealed class ImageUploadLimits
{
    public ImageUploadLimits(int maxFileSize, int maxDimension, int maxPixelBytes, int? maxOutputBytes = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFileSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDimension);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPixelBytes, 4);
        if (maxOutputBytes is <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxOutputBytes));

        MaxFileSize = maxFileSize;
        MaxDimension = maxDimension;
        MaxPixelBytes = maxPixelBytes;
        MaxOutputBytes = maxOutputBytes ?? maxFileSize;
    }

    public int MaxFileSize { get; }
    public int MaxDimension { get; }
    public int MaxPixelBytes { get; }
    public int MaxOutputBytes { get; }

    internal bool AllowsDimensions(int width, int height) =>
        width > 0 && height > 0 && width <= MaxDimension && height <= MaxDimension &&
        (long)width * height <= MaxPixelBytes / 4;
}
