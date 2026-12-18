using System.Security.Cryptography;
using System.Text.Json;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity.Services;

/// <summary>Protects the recipient and Identity code together for a browser password reset.</summary>
public sealed class PasswordResetLink
{
    [Personal] public required string Email { get; init; }
    [Sensitive] public required string Code { get; init; }

    public static string CreateTicket<TUser>(IServiceProvider services, string email, string code) where TUser : class
    {
        var lifetime = services.GetRequiredService<IOptions<DataProtectionTokenProviderOptions>>().Value.TokenLifespan;
        var payload = JsonSerializer.Serialize(new PasswordResetLink { Email = email, Code = code });
        return Protector<TUser>(services).Protect(payload, lifetime);
    }

    public static PasswordResetLink? ReadTicket<TUser>(IServiceProvider services, string? ticket) where TUser : class
    {
        if (string.IsNullOrWhiteSpace(ticket)) return null;
        try
        {
            var payload = Protector<TUser>(services).Unprotect(ticket, out _);
            return JsonSerializer.Deserialize<PasswordResetLink>(payload);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Check for expired or already used links without consuming the code.</summary>
    public async Task<bool> IsValidAsync<TUser>(UserManager<TUser> users) where TUser : class
    {
        var user = await users.FindByEmailAsync(Email);
        if (user == null || !await users.IsEmailConfirmedAsync(user) || IdentityApiHelper.DecodeToken(Code) is not { } token)
            return false;

        return await users.VerifyUserTokenAsync(user, users.Options.Tokens.PasswordResetTokenProvider,
            UserManager<TUser>.ResetPasswordTokenPurpose, token);
    }

    private static ITimeLimitedDataProtector Protector<TUser>(IServiceProvider services) where TUser : class =>
        services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("DRN.Identity.PasswordResetLink.v1", typeof(TUser).FullName!)
            .ToTimeLimitedDataProtector();
}
