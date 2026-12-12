using System.ComponentModel.DataAnnotations;
using System.Text;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using Flurl;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Razor Page for authenticator enrollment and recovery code replacement. Render the QR code in the application.</summary>
[Authorize(IdentityMfaPolicy.BrowserEnrollment)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public abstract class EnableAuthenticatorPageModel<TUser>(SignInManager<TUser> signInManager,
    IOptions<AuthorizationOptions> authorization, AuthenticationClaimConfig claims) : PageModel where TUser : class
{
    protected abstract string LoginPageName { get; }
    protected abstract string LogoutPageName { get; }

    [Sensitive, BindProperty, FromForm] public QrCodeVerifyModel QrCodeVerify { get; set; } = new();

    [Sensitive] public string SharedKey { get; set; } = string.Empty;
    [Sensitive] public string AuthenticatorUri { get; set; } = string.Empty;
    [Sensitive] public string[] RecoveryCodes { get; set; } = [];
    [Sensitive(false, Justification = "Recovery code availability flag.")]
    public bool HasRecoveryCodes => RecoveryCodes.Length > 0;
    [Sensitive(false, Justification = "User store capability flag for recovery code generation.")]
    public bool CanGenerateCodes => signInManager.UserManager.SupportsUserTwoFactorRecoveryCodes;
    public bool SetupCompleted { get; private set; }
    [Sensitive(false, Justification = "Authenticator enrollment status flag.")]
    public bool AuthenticatorEnabled { get; private set; }

    public Task<IActionResult> OnGetAsync() => ManageAsync(verify: false);

    public Task<IActionResult> OnPostVerifyAsync() => ManageAsync(verify: true);

    private async Task<IActionResult> ManageAsync(bool verify)
    {
        var userManager = signInManager.UserManager;
        var user = await IdentityMfaPolicy.GetAccountAsync(userManager, User, claims);
        if (user == null)
            return RedirectToPage(LogoutPageName);
        if (!userManager.SupportsUserTwoFactor || !userManager.SupportsUserAuthenticatorKey)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        AuthenticatorEnabled = await userManager.GetTwoFactorEnabledAsync(user);
        var enforced = MfaAuthorization.IsMfaEnforced(authorization.Value);
        if (!IdentityMfaPolicy.CanManage(User, AuthenticatorEnabled, enforced, claims))
            return Forbid(IdentityConstants.ApplicationScheme);

        if (AuthenticatorEnabled && !CanGenerateCodes)
            return Page();
        if (!verify || !ModelState.IsValid)
            return await LoadSharedKeyAndQrCodeUriAsync(user);

        return await VerifyAndEnableAsync(user);
    }

    private async Task<IActionResult> VerifyAndEnableAsync(TUser user)
    {
        var userManager = signInManager.UserManager;
        var verificationCode = IdentityMfaPolicy.NormalizeAuthenticatorCode(QrCodeVerify.Code);
        var is2FaTokenValid = await userManager.VerifyTwoFactorTokenAsync(user, userManager.Options.Tokens.AuthenticatorTokenProvider, verificationCode);

        if (!is2FaTokenValid)
        {
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged, "failed",
                "setup_verification_failed", LogLevel.Warning, HttpContext);
            ModelState.AddModelError($"{nameof(QrCodeVerify)}.{nameof(QrCodeVerify.Code)}", "Verification code is invalid.");
            return await LoadSharedKeyAndQrCodeUriAsync(user);
        }

        if (!AuthenticatorEnabled)
        {
            var enableResult = await userManager.SetTwoFactorEnabledAsync(user, true);
            if (!enableResult.Succeeded)
            {
                ModelState.AddModelError(string.Empty, "Unable to enable two-factor authentication. Please try again.");
                return await LoadSharedKeyAndQrCodeUriAsync(user);
            }
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged, "enabled",
                "authenticator_enabled", LogLevel.Information, HttpContext);
        }

        if (CanGenerateCodes && (AuthenticatorEnabled || await NeedsInitialRecoveryCodesAsync(user)))
        {
            RecoveryCodes = await IdentityMfaPolicy.GenerateRecoveryCodesAsync(HttpContext, signInManager, user, AuthenticatorEnabled) ?? [];
            if (AuthenticatorEnabled && !HasRecoveryCodes)
            {
                ModelState.AddModelError(string.Empty, "Unable to generate recovery codes. Please try again.");
                return Page();
            }
        }
        await IdentityMfaPolicy.SignOutBrowserAsync(HttpContext, signInManager);
        SetupCompleted = true;
        await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "forced",
            AuthenticatorEnabled ? "recovery_codes_sign_out" : "enrollment_sign_out",
            LogLevel.Information, HttpContext);

        return Page();
    }

    private async Task<bool> NeedsInitialRecoveryCodesAsync(TUser user)
    {
        try
        {
            return await signInManager.UserManager.CountRecoveryCodesAsync(user) == 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Preserve any existing codes when the store cannot confirm that none remain.
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed",
                "recovery_codes_count_failed", LogLevel.Warning, HttpContext);
            return false;
        }
    }

    private async Task<IActionResult> LoadSharedKeyAndQrCodeUriAsync(TUser user)
    {
        if (AuthenticatorEnabled) return Page();

        var userManager = signInManager.UserManager;
        var (result, unformattedKey) = await IdentityMfaPolicy.GetOrCreateAuthenticatorKeyAsync(HttpContext, signInManager, user);
        if (!result.Succeeded && result.Errors.Any(error => error.Code == userManager.ErrorDescriber.InvalidToken().Code))
        {
            await IdentityMfaPolicy.SignOutBrowserAsync(HttpContext, signInManager);
            return RedirectToPage(LoginPageName);
        }
        if (!result.Succeeded || unformattedKey == null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);

        var accountLabel = userManager.SupportsUserEmail ? await userManager.GetEmailAsync(user) : null;
        if (string.IsNullOrEmpty(accountLabel))
            accountLabel = await userManager.GetUserNameAsync(user) ?? await userManager.GetUserIdAsync(user);

        SharedKey = FormatKey(unformattedKey.ToLowerInvariant());
        AuthenticatorUri = GenerateQrCodeUri(accountLabel, unformattedKey.ToUpperInvariant());

        return Page();
    }

    private string GenerateQrCodeUri(string accountLabel, string secret)
    {
        var services = HttpContext.RequestServices;
        var issuer = services.GetService<IAppSettings>()?.ApplicationName ?? services.GetRequiredService<IHostEnvironment>().ApplicationName;
        return IdentityMfaPolicy.TotpBaseUri
            .AppendPathSegment($"{issuer}:{accountLabel}")
            .SetQueryParam("secret", secret)
            .SetQueryParam("issuer", issuer)
            .SetQueryParam("digits", 6);
    }

    private static string FormatKey(string unformattedKey)
    {
        var result = new StringBuilder();
        var currentPosition = 0;
        while (currentPosition + 4 < unformattedKey.Length)
        {
            result.Append(unformattedKey.AsSpan(currentPosition, 4)).Append(' ');
            currentPosition += 4;
        }

        if (currentPosition < unformattedKey.Length)
            result.Append(unformattedKey.AsSpan(currentPosition));

        return result.ToString();
    }
}

public class QrCodeVerifyModel
{
    [Required]
    [StringLength(7, ErrorMessage = "The {0} must be at least {2} and at most {1} characters long.", MinimumLength = 6)]
    [DataType(DataType.Text)]
    [Display(Name = "Verification Code")]
    [Sensitive]
    public string Code { get; init; } = string.Empty;
}
