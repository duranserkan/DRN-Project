using Microsoft.AspNetCore.Identity;

namespace DRN.Framework.Hosting.Identity;

internal static class IdentityLoginDefaults
{
    public const string PrimaryFactorStage = "Password";
    public const string InvalidLoginMessage = "Invalid email or password.";
    public const int MaxRecoveryCodeLength = 64;
    public static readonly TimeSpan MfaSetupCredentialLifetime = TimeSpan.FromMinutes(5);
}

public static class DrnIdentityDefaults
{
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

        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);

        options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
    }
}
