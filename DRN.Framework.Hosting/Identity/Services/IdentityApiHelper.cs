// This file is licensed to you under the MIT license.

using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;

namespace DRN.Framework.Hosting.Identity.Services;

public static class IdentityApiHelper
{
    // Identity's EF store permits existing addresses up to its 256-character column limit.
    public const int MaxEmailLength = 256;
    public static readonly EmailAddressAttribute EmailAddressAttribute = new();

    public static bool IsValidEmail([NotNullWhen(true)] string? email) =>
        email is { Length: > 0 and <= MaxEmailLength } && IdentityEmailAddressAttribute.HasValidFormat(email);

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
        // We expect a single error code and description in the normal case.
        // This could be golfed with GroupBy and ToDictionary, but perf! :P
        Debug.Assert(!result.Succeeded);
        var errorDictionary = new Dictionary<string, string[]>(1);

        foreach (var error in result.Errors)
        {
            string[] newDescriptions;

            if (errorDictionary.TryGetValue(error.Code, out var descriptions))
            {
                newDescriptions = new string[descriptions.Length + 1];
                Array.Copy(descriptions, newDescriptions, descriptions.Length);
                newDescriptions[descriptions.Length] = error.Description;
            }
            else
            {
                newDescriptions = [error.Description];
            }

            errorDictionary[error.Code] = newDescriptions;
        }

        return TypedResults.ValidationProblem(errorDictionary);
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
