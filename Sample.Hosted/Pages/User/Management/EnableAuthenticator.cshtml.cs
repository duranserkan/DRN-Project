using System.ComponentModel.DataAnnotations;
using System.Text;
using DRN.Framework.Hosting.Identity;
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
public class EnableAuthenticator(SignInManager<SampleUser> signInManager, UserManager<SampleUser> userManager) : PageModel
{
    private static readonly Uri TotpBaseUri = new UriBuilder("otpauth", "totp").Uri;

    [Sensitive, BindProperty] public QrCodeVerifyModel QrCodeVerify { get; set; } = new();

    [Sensitive] public string SharedKey { get; set; } = string.Empty;
    [Sensitive] public string AuthenticatorUri { get; set; } = string.Empty;
    [Sensitive] public string[] RecoveryCodes { get; set; } = [];
    [Sensitive(false, Justification = "Recovery code availability flag.")]
    public bool HasRecoveryCodes => RecoveryCodes.Length > 0;

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
            return this.ReturnLogoutPage();

        if (!await CanManageAsync(user))
            return Forbid(IdentityConstants.ApplicationScheme);

        return await LoadSharedKeyAndQrCodeUriAsync(user);
    }

    public async Task<IActionResult> OnPostVerifyAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null)
            return this.ReturnLogoutPage();

        if (!await CanManageAsync(user))
            return Forbid(IdentityConstants.ApplicationScheme);

        if (!ModelState.IsValid)
            return await LoadSharedKeyAndQrCodeUriAsync(user);

        var verificationCode = QrCodeVerify.Code.Replace(" ", string.Empty).Replace("-", string.Empty);
        var is2FaTokenValid = await userManager.VerifyTwoFactorTokenAsync(user, userManager.Options.Tokens.AuthenticatorTokenProvider, verificationCode);

        if (!is2FaTokenValid)
        {
            ModelState.AddModelError($"{nameof(QrCodeVerify)}.{nameof(QrCodeVerify.Code)}", "Verification code is invalid.");
            return await LoadSharedKeyAndQrCodeUriAsync(user);
        }

        var enableResult = await userManager.SetTwoFactorEnabledAsync(user, true);
        if (!enableResult.Succeeded)
        {
            var hasError = false;
            foreach (var error in enableResult.Errors)
            {
                ModelState.AddModelError(string.Empty, error.Description);
                hasError = true;
            }

            if (!hasError)
                ModelState.AddModelError(string.Empty, "Unable to enable two-factor authentication. Please try again.");

            return await LoadSharedKeyAndQrCodeUriAsync(user);
        }

        var recoveryCodes = await userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
        RecoveryCodes = recoveryCodes?.ToArray() ?? [];

        await signInManager.SignOutAsync();

        return Page();
    }

    private async Task<bool> CanManageAsync(SampleUser user)
    {
        var services = HttpContext.RequestServices;
        var config = services.GetRequiredService<AuthenticationClaimConfig>();
        var enforced = MfaAuthorization.IsMfaEnforced(services.GetRequiredService<IOptions<AuthorizationOptions>>().Value);
        return IdentityMfaPolicy.CanManage(User, await userManager.GetTwoFactorEnabledAsync(user), enforced, config);
    }

    public string GenerateQrCodeImageAsBase64()
    {
        using var qrGenerator = new QRCodeGenerator();
        using var qrCodeData = qrGenerator.CreateQrCode(AuthenticatorUri, QRCodeGenerator.ECCLevel.Q);

        var qrCode = new Base64QRCode(qrCodeData);

        return qrCode.GetGraphic(20);
    }

    private async Task<IActionResult> LoadSharedKeyAndQrCodeUriAsync(SampleUser user)
    {
        var unformattedKey = await userManager.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(unformattedKey))
        {
            var reset = await userManager.ResetAuthenticatorKeyAsync(user);
            if (!reset.Succeeded)
                return StatusCode(StatusCodes.Status503ServiceUnavailable);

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
