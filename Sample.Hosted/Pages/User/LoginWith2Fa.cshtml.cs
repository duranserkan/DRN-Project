using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Identity;
using Sample.Hosted.Extensions;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using IdentitySignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace Sample.Hosted.Pages.User;

[Authorize(IdentityMfaPolicy.Challenge)]
public class LoginWith2Fa(SignInManager<SampleUser> signInManager) : PageModel
{
    private const string InvalidCodeAttempts = nameof(InvalidCodeAttempts);

    [BindProperty]
    public Login2FaModel Login2FaModel { get; set; } = new();

    public IActionResult OnGet(bool rememberMe, string? returnUrl = null)
    {
        if (!MfaPrincipal.HasState(User, MfaClaimValues.MfaInProgress))
            return RedirectToPage(Get.Page.User.Login);

        var safeReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : string.Empty;
        Login2FaModel.RememberMe = rememberMe;
        Login2FaModel.ReturnUrl = safeReturnUrl;

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        if (!MfaPrincipal.HasState(User, MfaClaimValues.MfaInProgress))
            return RedirectToPage(Get.Page.User.Login);

        var pendingUser = await signInManager.GetTwoFactorAuthenticationUserAsync();
        if (pendingUser == null)
        {
            var principal = User;
            AuthAuditLogging.LogSignInFailure(signInManager.Logger, principal,
                HttpContext.RequestServices?.GetService<AuthenticationClaimConfig>(),
                "TwoFactor", "missing_two_factor_session", httpContext: HttpContext);
            ResetInvalidCodeAttempts(HttpContext);
            await signInManager.SignOutAsync();
            signInManager.LogIdentityEvent(principal, HostingLogEvents.IdentityRevocation, "forced",
                "expired_two_factor_sign_out", LogLevel.Warning, HttpContext);
            return RedirectToPage(Get.Page.User.Login);
        }

        if (signInManager.UserManager.GetUserId(User) != await signInManager.UserManager.GetUserIdAsync(pendingUser))
        {
            await signInManager.LogSignInFailureAsync(pendingUser, "TwoFactor", "account_mismatch", HttpContext);
            return Forbid(IdentityConstants.ApplicationScheme);
        }

        if (!ModelState.IsValid)
            return Page();

        var result = await VerifyCodeAsync();
        if (result == null) return Page();
        if (result.Succeeded)
        {
            ResetInvalidCodeAttempts(HttpContext);

            var targetReturnUrl = !string.IsNullOrEmpty(Login2FaModel.ReturnUrl) ? Login2FaModel.ReturnUrl : returnUrl;
            // ReturnUrl is already a browser URL, including any deployment prefix.
            return Url.IsLocalUrl(targetReturnUrl)
                ? LocalRedirect(targetReturnUrl)
                : RedirectToPage(Get.Page.Root.Home);
        }

        return await HandleFailureAsync(pendingUser, result);
    }

    private async Task<IdentitySignInResult?> VerifyCodeAsync()
    {
        if (Login2FaModel.UseRecoveryCode)
            return await signInManager.TwoFactorRecoveryCodeSignInAsync(Login2FaModel.TwoFactorCode.Trim());

        var authenticatorCode = PageModelExtensions.NormalizeAuthenticatorCode(Login2FaModel.TwoFactorCode);
        if (authenticatorCode.Length != 6 || !authenticatorCode.All(char.IsAsciiLetterOrDigit))
        {
            ModelState.AddModelError($"{nameof(Login2FaModel)}.{nameof(Login2FaModel.TwoFactorCode)}",
                "Enter a 6-character authenticator code, or select \"Use a recovery code\".");
            return null;
        }

        return await signInManager.TwoFactorAuthenticatorSignInAsync(
            authenticatorCode, Login2FaModel.RememberMe, rememberClient: false);
    }

    private async Task<IActionResult> HandleFailureAsync(SampleUser pendingUser, IdentitySignInResult result)
    {
        if (result.IsLockedOut)
        {
            ResetInvalidCodeAttempts(HttpContext);
            await signInManager.SignOutAsync();
            await signInManager.LogIdentityEventAsync(pendingUser, HostingLogEvents.IdentityRevocation, "forced",
                "lockout_sign_out", LogLevel.Warning, HttpContext);
            return RedirectToPage(Get.Page.User.Lockout);
        }

        if (signInManager is not DrnSignInManager<SampleUser>)
        {
            var stage = Login2FaModel.UseRecoveryCode ? "RecoveryCode" : "Authenticator";
            await signInManager.LogSignInResultFailureAsync(pendingUser, stage, result, HttpContext);
        }

        ModelState.AddModelError(string.Empty, Login2FaModel.UseRecoveryCode ? "Invalid recovery code." : "Invalid authenticator code.");

        var invalidCodeAttempt = TrackInvalidCodeAttempt(HttpContext);
        if (invalidCodeAttempt > 1)
            ModelState.AddModelError(string.Empty, "Invalid code again? Try logging out and back in.");

        return Page();
    }

    public static int TrackInvalidCodeAttempt(HttpContext context)
    {
        var count = ReadInvalidCodeAttempts(context);
        var updatedCount = count + 1;

        context.Response.Cookies.Append(
            InvalidCodeAttempts,
            updatedCount.ToString(CultureInfo.InvariantCulture),
            CreateInvalidCodeAttemptsCookieOptions(context, PageModelExtensions.PartialMfaCookieLifetime));

        return updatedCount;
    }

    public static void ResetInvalidCodeAttempts(HttpContext context) =>
        context.Response.Cookies.Delete(InvalidCodeAttempts, CreateInvalidCodeAttemptsCookieOptions(context));

    [SuppressMessage("SonarQube", "S2092", Justification = "UseCookiePolicy enforces Secure outside Development. Local HTTP development follows the request scheme.")]
    private static CookieOptions CreateInvalidCodeAttemptsCookieOptions(HttpContext context, TimeSpan? maxAge = null) => new()
    {
        HttpOnly = true,
        IsEssential = true,
        MaxAge = maxAge,
        SameSite = SameSiteMode.Strict,
        Secure = context.Request.IsHttps
    };

    private static int ReadInvalidCodeAttempts(HttpContext context)
    {
        var cookieValue = context.Request.Cookies[InvalidCodeAttempts];
        return int.TryParse(cookieValue, NumberStyles.None, CultureInfo.InvariantCulture, out var count) &&
               count < int.MaxValue
            ? count
            : 0;
    }
}

public class Login2FaModel
{
    public string? ReturnUrl { get; set; }

    [Required]
    [StringLength(64, MinimumLength = 6)]
    [DataType(DataType.Text)]
    [Display(Name = "Authenticator or recovery code")]
    [Sensitive]
    public string TwoFactorCode { get; init; } = string.Empty;

    [Display(Name = "Use a recovery code")]
    [Sensitive(false, Justification = "Recovery code input mode toggle.")]
    public bool UseRecoveryCode { get; init; }

    [Display(Name = "Remember me?")]
    public bool RememberMe { get; set; }
}
