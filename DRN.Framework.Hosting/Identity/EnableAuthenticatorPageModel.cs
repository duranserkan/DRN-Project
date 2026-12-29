using System.ComponentModel.DataAnnotations;
using System.Text;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth.MFA;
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
[IdentityRequest]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public abstract class EnableAuthenticatorPageModel<TUser>(SignInManager<TUser> signInManager,
    IOptions<AuthorizationOptions> authorization, AuthenticationClaimConfig claims) : PageModel where TUser : class
{
    protected virtual string LoginPageName => IdentityPageModelExtensions.ResolveDiscoveredPageName(
        this, static routes => routes?.LoginPageName, nameof(LoginPageName), "marked with [IdentityLoginPage]");
    protected virtual string LogoutPageName => IdentityPageModelExtensions.ResolveDiscoveredPageName(
        this, static routes => routes?.LogoutPageName, nameof(LogoutPageName), "marked with [IdentityLogoutPage]");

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

    public Task<IActionResult> OnGetAsync() => ManageAsync(EnrollmentAction.View);

    public Task<IActionResult> OnPostStartAsync() => ManageAsync(EnrollmentAction.Start);

    public Task<IActionResult> OnPostVerifyAsync() => ManageAsync(EnrollmentAction.Verify);

    private enum EnrollmentAction { View, Start, Verify }

    private async Task<IActionResult> ManageAsync(EnrollmentAction action)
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

        if (action == EnrollmentAction.View || (AuthenticatorEnabled && !CanGenerateCodes))
            return Page();
        if (action == EnrollmentAction.Start)
        {
            // Start has no verification input. Only the next form requires a code.
            ModelState.Clear();
            return await LoadSharedKeyAndQrCodeUriAsync(user);
        }
        return await VerifyAsync(user);
    }

    private async Task<IActionResult> VerifyAsync(TUser user)
    {
        var malformedCode = !string.IsNullOrEmpty(QrCodeVerify.Code) &&
                            QrCodeVerify.Code.Length is < TotpUtils.DefaultDigits or > QrCodeVerifyModel.MaxCodeLength;
        if (!ModelState.IsValid && !malformedCode) return Page();

        var change = AuthenticatorEnabled ? FactorChange.ReplaceRecoveryCodes : FactorChange.Enroll;
        var result = await IdentityFactorProof.ApplyAsync(HttpContext, signInManager, user, QrCodeVerify.Code, change);
        if (result.Status != FactorChangeStatus.Applied)
        {
            if (result.Status == FactorChangeStatus.Unavailable)
                ModelState.AddModelError(string.Empty, "Authenticator verification is unavailable. Please try again later.");
            else if (result.Status == FactorChangeStatus.ReplacementFailed)
                ModelState.AddModelError(string.Empty, "Unable to generate recovery codes. Please try again.");
            else if (result.Status == FactorChangeStatus.WriteFailed)
                ModelState.AddModelError(string.Empty, "Unable to enable two-factor authentication. Please try again.");
            else
                ModelState.AddModelError($"{nameof(QrCodeVerify)}.{nameof(QrCodeVerify.Code)}", "Verification code is invalid.");
            return Page();
        }
        RecoveryCodes = result.RecoveryCodes ?? [];
        SetupCompleted = true;
        await IdentityMfaPolicy.SignOutBrowserAsync(HttpContext, signInManager, user,
            AuthenticatorEnabled ? "recovery_codes_sign_out" : "enrollment_sign_out", LogLevel.Information);
        return Page();
    }

    private async Task<IActionResult> LoadSharedKeyAndQrCodeUriAsync(TUser user)
    {
        if (AuthenticatorEnabled) return Page();

        var userManager = signInManager.UserManager;
        var (result, unformattedKey) = await IdentityMfaPolicy.GetOrCreateAuthenticatorKeyAsync(HttpContext, signInManager, user);
        if (!result.Succeeded && IdentityApiHelper.HasErrorCode(result, userManager.ErrorDescriber.InvalidToken().Code))
        {
            await IdentityMfaPolicy.SignOutBrowserAsync(HttpContext, signInManager, user, "setup_session_sign_out");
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
        return IdentityAuthenticatorSetup.TotpBaseUri
            .AppendPathSegment($"{issuer}:{accountLabel}")
            .SetQueryParam("secret", secret)
            .SetQueryParam("issuer", issuer)
            .SetQueryParam("digits", TotpUtils.DefaultDigits);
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
    internal const int MaxCodeLength = TotpUtils.DefaultDigits + 1;

    [Required]
    [StringLength(MaxCodeLength, ErrorMessage = "The {0} must be at least {2} and at most {1} characters long.", MinimumLength = TotpUtils.DefaultDigits)]
    [DataType(DataType.Text)]
    [Display(Name = "Verification Code")]
    [Sensitive]
    public string Code { get; init; } = string.Empty;
}
