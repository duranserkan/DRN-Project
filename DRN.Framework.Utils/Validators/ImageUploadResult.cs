namespace DRN.Framework.Utils.Validators;

public enum ImageUploadStatus
{
    InvalidImage,
    Success,
    TooLarge,
    DimensionsExceeded,
    UnsupportedPng,
    ProcessingFailed
}

/// <summary>Contains freshly encoded bytes on success and an empty array for rejected uploads.</summary>
public readonly struct ImageUploadResult
{
    private readonly byte[]? _imageData;

    internal ImageUploadResult(ImageUploadStatus status) => Status = status;

    internal ImageUploadResult(byte[] imageData)
    {
        _imageData = imageData;
        Status = ImageUploadStatus.Success;
    }

    public ImageUploadStatus Status { get; }

    [Personal]
    public byte[] ImageData => _imageData ?? [];
}
