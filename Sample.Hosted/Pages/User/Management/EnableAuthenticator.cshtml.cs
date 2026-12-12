using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth;
using Flurl;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using QRCoder;
using Sample.Hosted.Extensions;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Hosted.Pages.User.Management;

[Authorize(IdentityMfaPolicy.BrowserEnrollment)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public class EnableAuthenticator(SignInManager<SampleUser> signInManager, UserManager<SampleUser> userManager,
    IOptions<AuthorizationOptions> authorization, AuthenticationClaimConfig claims) : PageModel
{
    private static readonly Uri TotpBaseUri = new UriBuilder("otpauth", "totp").Uri;

    [Sensitive, BindProperty] public QrCodeVerifyModel QrCodeVerify { get; set; } = new();

    [Sensitive] public string SharedKey { get; set; } = string.Empty;
    [Sensitive] public string AuthenticatorUri { get; set; } = string.Empty;
    [Sensitive] public string[] RecoveryCodes { get; set; } = [];
    [Sensitive(false, Justification = "Recovery code availability flag.")]
    public bool HasRecoveryCodes => RecoveryCodes.Length > 0;
    public bool SetupCompleted { get; private set; }
    [Sensitive(false, Justification = "Authenticator enrollment status flag.")]
    public bool AuthenticatorEnabled { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
            return this.ReturnLogoutPage();

        AuthenticatorEnabled = await userManager.GetTwoFactorEnabledAsync(user);
        if (!CanManage(AuthenticatorEnabled))
            return Forbid(IdentityConstants.ApplicationScheme);

        return await LoadSharedKeyAndQrCodeUriAsync(user);
    }

    public async Task<IActionResult> OnPostVerifyAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
            return this.ReturnLogoutPage();

        AuthenticatorEnabled = await userManager.GetTwoFactorEnabledAsync(user);
        if (!CanManage(AuthenticatorEnabled))
            return Forbid(IdentityConstants.ApplicationScheme);

        if (!ModelState.IsValid)
            return await LoadSharedKeyAndQrCodeUriAsync(user);

        var verificationCode = PageModelExtensions.NormalizeAuthenticatorCode(QrCodeVerify.Code);
        var is2FaTokenValid = await userManager.VerifyTwoFactorTokenAsync(user, userManager.Options.Tokens.AuthenticatorTokenProvider, verificationCode);

        if (!is2FaTokenValid)
        {
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged, "failed",
                "setup_verification_failed", LogLevel.Warning, HttpContext);
            ModelState.AddModelError($"{nameof(QrCodeVerify)}.{nameof(QrCodeVerify.Code)}", "Verification code is invalid.");
            return await LoadSharedKeyAndQrCodeUriAsync(user);
        }

        var enableResult = AuthenticatorEnabled ? IdentityResult.Success : await userManager.SetTwoFactorEnabledAsync(user, true);
        if (!enableResult.Succeeded)
        {
            this.AddIdentityErrors(enableResult, "Unable to enable two-factor authentication. Please try again.");
            return await LoadSharedKeyAndQrCodeUriAsync(user);
        }
        if (!AuthenticatorEnabled)
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged, "enabled",
                "authenticator_enabled", LogLevel.Information, HttpContext);

        var recoveryCodes = (await userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, 10))?.ToArray();
        if (recoveryCodes is not { Length: > 0 })
        {
            RecoveryCodes = [];
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed",
                "recovery_codes_generation_failed", LogLevel.Warning, HttpContext);
            if (AuthenticatorEnabled)
            {
                ModelState.AddModelError(string.Empty, "Unable to generate recovery codes. Please try again.");
                return Page();
            }
        }
        else
        {
            RecoveryCodes = recoveryCodes;
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "generated",
                AuthenticatorEnabled ? "recovery_codes_regenerated" : "recovery_codes_generated",
                LogLevel.Information, HttpContext);
        }
        SetupCompleted = true;

        await signInManager.SignOutAsync();
        HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
        await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "forced",
            AuthenticatorEnabled ? "recovery_codes_sign_out" : "enrollment_sign_out",
            LogLevel.Information, HttpContext);

        return Page();
    }

    private bool CanManage(bool authenticatorEnabled)
    {
        var enforced = MfaAuthorization.IsMfaEnforced(authorization.Value);
        return IdentityMfaPolicy.CanManage(User, authenticatorEnabled, enforced, claims);
    }

    public string GenerateQrCodeImageAsBase64()
    {
        using var qrGenerator = new QRCodeGenerator();
        using var qrCodeData = qrGenerator.CreateQrCode(AuthenticatorUri, QRCodeGenerator.ECCLevel.Q);

        using var qrCode = new Base64QRCode(qrCodeData);

        return qrCode.GetGraphic(20);
    }

    private async Task<IActionResult> LoadSharedKeyAndQrCodeUriAsync(SampleUser user)
    {
        if (AuthenticatorEnabled) return Page();

        var unformattedKey = await userManager.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(unformattedKey))
        {
            var reset = await userManager.ResetAuthenticatorKeyAsync(user);
            if (!reset.Succeeded)
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityFactorChanged, "generated",
                "shared_key_generated", LogLevel.Information, HttpContext);

            unformattedKey = await userManager.GetAuthenticatorKeyAsync(user);

            if (string.IsNullOrEmpty(unformattedKey))
                throw new NotSupportedException("The user manager must produce an authenticator key after reset.");
        }

        var accountLabel = await userManager.GetEmailAsync(user);
        if (string.IsNullOrEmpty(accountLabel))
            accountLabel = !string.IsNullOrEmpty(user.Email) ? user.Email : user.UserName ?? user.Id;

        SharedKey = FormatKey(unformattedKey.ToLowerInvariant());
        AuthenticatorUri = GenerateQrCodeUri(accountLabel, unformattedKey.ToUpperInvariant());

        return Page();
    }

    private static string GenerateQrCodeUri(string email, string secret)
    {
        var issuer = ScopeContext.Settings.ApplicationName;
        return TotpBaseUri
            .AppendPathSegment($"{issuer}:{email}")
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
