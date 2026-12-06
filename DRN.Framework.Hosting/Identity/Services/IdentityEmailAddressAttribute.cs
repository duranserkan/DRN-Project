using System.ComponentModel.DataAnnotations;
using System.Net.Mail;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace DRN.Framework.Hosting.Identity.Services;

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class IdentityEmailAddressAttribute() : DataTypeAttribute(DataType.EmailAddress), IClientModelValidator
{
    internal static bool HasValidFormat(string email) =>
        IdentityApiHelper.EmailAddressAttribute.IsValid(email) &&
        !email.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)) &&
        MailAddress.TryCreate(email, out var address) && address.Address == email;

    public override bool IsValid(object? value) => value == null || value is string email && HasValidFormat(email);

    public void AddValidation(ClientModelValidationContext context)
    {
        context.Attributes.TryAdd("data-val", "true");
        context.Attributes.TryAdd("data-val-email", FormatErrorMessage(context.ModelMetadata.GetDisplayName()));
    }
}
