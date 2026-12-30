using System.ComponentModel.DataAnnotations;
using System.Globalization;

namespace DRN.Framework.Hosting.Validation;

/// <summary>
/// Checks a nonempty file's reported length and final extension without opening the stream.
/// Use <see cref="RequiredAttribute"/> for missing files and validate the content separately.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class FileUploadAttribute : ValidationAttribute
{
    private readonly long _maxBytes;
    private readonly string[] _extensions;

    /// <summary>Resource property on ErrorMessageResourceType for an empty file. {0} is the display name.</summary>
    public string? EmptyFileResourceName { get; set; }

    /// <summary>Resource property for an oversized file. {0} is the display name and {1} is the maximum in bytes.</summary>
    public string? TooLargeResourceName { get; set; }

    /// <summary>Resource property for a disallowed extension. {0} is the display name and {1} lists allowed extensions.</summary>
    public string? InvalidExtensionResourceName { get; set; }

    public FileUploadAttribute(long maxBytes, params string[] extensions)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        ArgumentNullException.ThrowIfNull(extensions);
        if (extensions.Length == 0)
            throw new ArgumentException("Specify at least one allowed extension.", nameof(extensions));

        foreach (var extension in extensions)
            if (string.IsNullOrWhiteSpace(extension) || extension.Length < 2 || extension[0] != '.' ||
                !Path.GetExtension(extension.AsSpan()).SequenceEqual(extension))
                throw new ArgumentException("Use a single extension including its leading dot, such as .png.", nameof(extensions));

        _maxBytes = maxBytes;
        _extensions = [.. extensions];
    }

    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        if (value is null)
            return ValidationResult.Success;
        if (value is not IFormFile file || file.Length <= 0)
            return Error(validationContext, EmptyFileResourceName, "Choose a non-empty file.");
        if (file.Length > _maxBytes)
        {
            var limit = _maxBytes % 1024 == 0 ? $"{_maxBytes / 1024} KiB" : $"{_maxBytes} bytes";
            return Error(validationContext, TooLargeResourceName, $"Choose a file no larger than {limit}.", _maxBytes);
        }

        var extension = Path.GetExtension(file.FileName.AsSpan());
        foreach (var allowed in _extensions)
            if (extension.Equals(allowed, StringComparison.OrdinalIgnoreCase))
                return ValidationResult.Success;

        var extensions = string.Join(", ", _extensions);
        return Error(validationContext, InvalidExtensionResourceName, $"Choose a file with an allowed extension ({extensions}).", extensions);
    }

    private ValidationResult Error(ValidationContext? context, string? resourceName, string message, object? detail = null)
    {
        if (resourceName != null)
        {
            // DataAnnotations caches attributes across requests. Resolve the selected resource on a private copy.
            var localized = (FileUploadAttribute)MemberwiseClone();
            localized.ErrorMessageResourceName = resourceName;
            message = string.Format(CultureInfo.CurrentCulture, localized.ErrorMessageString, context?.DisplayName ?? "File", detail);
        }
        else if (ErrorMessage != null || ErrorMessageResourceName != null)
            message = FormatErrorMessage(context?.DisplayName ?? "File");

        return new ValidationResult(message, context?.MemberName is { } member ? [member] : null);
    }
}
