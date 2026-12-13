// This file is licensed to you under the MIT license.

using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity.Services;

public static class IdentityApiHelper
{
    // Identity's EF store permits existing addresses up to its 256-character column limit.
    public const int MaxEmailLength = 256;
    public static readonly EmailAddressAttribute EmailAddressAttribute = new();

    /// <summary>Perform the configured password hashing work on a login that found no account.</summary>
    public static void PerformMissingAccountCheck(HttpContext http)
    {
        var options = http.RequestServices?.GetService<IOptions<PasswordHasherOptions>>();
        _ = new PasswordHasher<object>(options).HashPassword(new object(), http.TraceIdentifier);
    }

    internal static string EncodeToken(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    internal static string? DecodeToken(string code)
    {
        try
        {
            return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(code));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static bool IsValidEmail([NotNullWhen(true)] string? email) =>
        email is { Length: > 0 and <= MaxEmailLength } && IdentityEmailAddressAttribute.HasValidFormat(email);

    public static bool IsValidAccountEmail(string email, IdentityOptions options) =>
        IsValidEmail(email) && (string.IsNullOrEmpty(options.User.AllowedUserNameCharacters) ||
                                email.All(options.User.AllowedUserNameCharacters.Contains));

    /// <summary>Builds a public registration result without revealing whether an identifier is taken.</summary>
    public static IdentityResult GetPublicRegistrationResult(IdentityResult result, IdentityErrorDescriber errors, string email)
    {
        if (result.Succeeded || !result.Errors.Any()) return result;

        var duplicateEmail = errors.DuplicateEmail(email).Code;
        var duplicateName = errors.DuplicateUserName(email).Code;
        var visible = result.Errors.Where(error => error.Code != duplicateEmail && error.Code != duplicateName).ToArray();
        return visible.Length == 0 ? IdentityResult.Success : IdentityResult.Failed(visible);
    }

    internal static IResult CreateEmailAdmissionResult(IdentityEmailAdmission admission) => admission switch
    {
        IdentityEmailAdmission.Acknowledged => TypedResults.Ok(),
        IdentityEmailAdmission.InvalidEmail => CreateValidationProblem("InvalidEmail", "Enter a valid email address."),
        IdentityEmailAdmission.QueueUnavailable => TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable),
        _ => throw new ArgumentOutOfRangeException(nameof(admission))
    };

    public static ValidationProblem CreateValidationProblem(string errorCode, string errorDescription) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> {
            { errorCode, [errorDescription] }
        });

    public static ValidationProblem CreateValidationProblem(IdentityResult result)
    {
        Debug.Assert(!result.Succeeded);
        var errors = result.Errors
            .GroupBy(error => error.Code, error => error.Description)
            .ToDictionary(group => group.Key, group => group.ToArray());
        return TypedResults.ValidationProblem(errors);
    }

    public static async Task<InfoResponse> CreateInfoResponseAsync<TUser>(TUser user, UserManager<TUser> userManager)
        where TUser : class
    {
        return new InfoResponse
        {
            Email = await userManager.GetEmailAsync(user) ?? throw new NotSupportedException("Users must have an email."),
            IsEmailConfirmed = await userManager.IsEmailConfirmedAsync(user),
        };
    }
}
