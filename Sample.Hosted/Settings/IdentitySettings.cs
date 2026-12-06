using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using Microsoft.AspNetCore.Identity;

namespace Sample.Hosted.Settings;

//https://learn.microsoft.com/en-us/aspnet/core/security/
//https://learn.microsoft.com/en-us/aspnet/core/security/authentication/identity
//https://learn.microsoft.com/en-us/aspnet/core/security/authentication/mfa
public static class IdentitySettings
{
    public const string QaApiPolicy = "QA.Api";
    public const string AllowedUserNameCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._@+";
    public const int MinPasswordLength = 8;

    public static void ApplyDefaults(IdentityOptions options)
    {
        options.User.RequireUniqueEmail = true;
        options.User.AllowedUserNameCharacters = AllowedUserNameCharacters;

        options.Password.RequireDigit = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireLowercase = true;
        options.Password.RequiredLength = MinPasswordLength;
        options.Password.RequiredUniqueChars = 1;
        options.Password.RequireNonAlphanumeric = true;

        options.Lockout.MaxFailedAccessAttempts = 3;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(1);
    }
}

[Config("Identity")]
public class IdentityConfig
{
    public bool RequireConfirmedAccount { get; init; } = true;
    [Sensitive(false, Justification = "Identity verification configuration flag.")]
    public bool RequireConfirmedPhoneNumber { get; init; }

    [Personal]
    public string? InitialSystemAdminEmail
    {
        get;
        init
        {
            field = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (field != null && (!IdentityApiHelper.IsValidEmail(field) ||
                                  field.Any(character => !IdentitySettings.AllowedUserNameCharacters.Contains(character))))
                throw ExceptionFor.Configuration("Identity:InitialSystemAdminEmail must be a valid Sample account email address.");
        }
    }

    internal bool IsInitialAdminEmail(string? email) =>
        InitialSystemAdminEmail != null && string.Equals(InitialSystemAdminEmail, email, StringComparison.OrdinalIgnoreCase);
}
