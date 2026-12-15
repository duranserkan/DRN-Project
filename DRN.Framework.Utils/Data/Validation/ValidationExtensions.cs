using System.ComponentModel.DataAnnotations;

namespace DRN.Framework.Utils.Data.Validation;

public static class ValidationExtensions
{
    public static Validation ValidateDataAnnotations(this object obj)
    {
        var validationResults = new List<ValidationResult>();
        var validationContext = new ValidationContext(obj);
        var isValid = Validator.TryValidateObject(obj, validationContext, validationResults, true);

        return new Validation
        {
            IsValid = isValid,
            Errors = validationResults
        };
    }

    public static void ValidateDataAnnotationsThrowIfInvalid(this object obj, string? messagePrefix = null)
    {
        if (GetValidationError(obj, messagePrefix) is { } message)
            throw ExceptionFor.Validation(message);
    }

    internal static void ValidateConfiguration(this object obj, string? messagePrefix = null)
    {
        if (GetValidationError(obj, messagePrefix) is { } message)
            throw ExceptionFor.Configuration(message);
    }

    private static string? GetValidationError(object obj, string? messagePrefix)
    {
        var result = obj.ValidateDataAnnotations();
        if (result.IsValid) return null;

        messagePrefix = string.IsNullOrWhiteSpace(messagePrefix) ? string.Empty : $"{messagePrefix}{Environment.NewLine}";
        var errorMessages = string.Join(Environment.NewLine, result.Errors.Select(e => e.ErrorMessage));
        return $"{messagePrefix}Validation failed:{Environment.NewLine}{errorMessages}";
    }
}
