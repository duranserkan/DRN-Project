// This file is licensed to you under the MIT license.

using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Text;
using DRN.Framework.Hosting.Logging;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity.Services;

public static class IdentityApiHelper
{
    // Identity's EF store permits existing addresses up to its 256-character column limit.
    public const int MaxEmailLength = 256;
    public static readonly EmailAddressAttribute EmailAddressAttribute = new();
    private static readonly object DummyObject = new();

    /// <summary>Perform the configured password hashing work on a login that found no account.</summary>
    public static void PerformMissingAccountCheck(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        HashWithDefaultOptions(http);
    }

    /// <summary>Perform password hashing work using the registered hasher when login fails without verifying a stored hash.</summary>
    public static void PerformMissingAccountCheck<TUser>(HttpContext http, UserManager<TUser>? userManager = null, TUser? user = null)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(http);
        var hasher = http.RequestServices?.GetService<IPasswordHasher<TUser>>() ?? userManager?.PasswordHasher;
        if (hasher == null)
        {
            HashWithDefaultOptions(http);
            return;
        }

        var seed = GetDummyPassword(http);
        if (user != null)
        {
            _ = hasher.HashPassword(user, seed);
            return;
        }

        try
        {
            _ = hasher.HashPassword(DummyUserFactory<TUser>.TryCreate()!, seed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            HashWithDefaultOptions(http);
        }
    }

    private static void HashWithDefaultOptions(HttpContext http)
    {
        var options = http.RequestServices?.GetService<IOptions<PasswordHasherOptions>>();
        _ = new PasswordHasher<object>(options).HashPassword(DummyObject, GetDummyPassword(http));
    }

    private static string GetDummyPassword(HttpContext http) =>
        string.IsNullOrEmpty(http.TraceIdentifier) ? "missing-account-check" : http.TraceIdentifier;

    private static class DummyUserFactory<TUser> where TUser : class
    {
        private static readonly Func<TUser>? Factory = CreateFactory();

        private static Func<TUser>? CreateFactory()
        {
            if (typeof(TUser).IsAbstract) return null;
            var constructor = typeof(TUser).GetConstructor(Type.EmptyTypes);
            return constructor == null ? null : Expression.Lambda<Func<TUser>>(Expression.New(constructor)).Compile();
        }

        internal static TUser? TryCreate() => Factory?.Invoke();
    }

    internal static async Task<bool> HasSkippedPasswordCheckAsync<TUser>(UserManager<TUser> userManager, TUser user,
        SignInResult result, bool wasLockedOut) where TUser : class =>
        !result.Succeeded && !result.RequiresTwoFactor &&
        (result.IsNotAllowed || wasLockedOut || (userManager.SupportsUserPassword && !await userManager.HasPasswordAsync(user)));

    internal static async Task<SignInResult> RunPasswordAttemptAsync<TUser>(HttpContext httpContext,
        SignInManager<TUser> signInManager, UserManager<TUser> userManager, TUser user,
        Func<Task<SignInResult>> attempt) where TUser : class
    {
        if (signInManager is DrnSignInManager<TUser>) return await attempt();

        var wasLockedOut = userManager.SupportsUserLockout && await userManager.IsLockedOutAsync(user);
        var result = await attempt();
        if (await HasSkippedPasswordCheckAsync(userManager, user, result, wasLockedOut))
            PerformMissingAccountCheck(httpContext, userManager, user);
        if (result.IsLockedOut)
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityAccountLockedOut,
                "locked_out", "account_locked_out", LogLevel.Warning, httpContext);
        else if (!result.Succeeded && !result.RequiresTwoFactor && result is not UnavailableSignInResult)
            await signInManager.LogSignInResultFailureAsync(user, IdentityLoginDefaults.PrimaryFactorStage, result, httpContext);
        return result;
    }

    internal static bool HasErrorCode(IdentityResult result, string code)
    {
        foreach (var error in result.Errors)
            if (error.Code == code) return true;
        return false;
    }

    internal static bool IsSingleError(IdentityResult result, string code)
    {
        var matched = false;
        foreach (var error in result.Errors)
        {
            if (matched || error.Code != code) return false;
            matched = true;
        }
        return matched;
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
                                email.AsSpan().IndexOfAnyExcept(options.User.AllowedUserNameCharacters) < 0);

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

    internal static ValidationProblem CreateValidationProblem(ModelStateDictionary modelState)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var (key, entry) in modelState)
        {
            var modelErrors = entry.Errors;
            if (modelErrors.Count == 0) continue;

            var messages = new string[modelErrors.Count];
            for (var i = 0; i < modelErrors.Count; i++)
                messages[i] = string.IsNullOrEmpty(modelErrors[i].ErrorMessage)
                    ? "The input was not valid."
                    : modelErrors[i].ErrorMessage;
            errors[key] = messages;
        }

        return TypedResults.ValidationProblem(errors);
    }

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
