using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;
using IdentitySignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Razor Page for completing a pending Identity sign-in with an authenticator or recovery code.</summary>
[Authorize(IdentityMfaPolicy.Challenge)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public abstract class LoginWith2FaPageModel<TUser>(SignInManager<TUser> signInManager) : PageModel where TUser : class
{
    protected abstract string LoginPageName { get; }
    protected abstract string LockoutPageName { get; }
    protected abstract string HomePageName { get; }

    protected virtual void OnChallengeEnded() { }
    protected virtual void OnInvalidCode() { }

    [BindProperty, FromForm]
    public Login2FaModel Login2FaModel { get; set; } = new();

    public IActionResult OnGet(bool rememberMe, string? returnUrl = null)
    {
        if (!MfaPrincipal.HasState(User, MfaClaimValues.MfaInProgress))
            return RedirectToPage(LoginPageName);

        var safeReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : string.Empty;
        Login2FaModel.RememberMe = rememberMe;
        Login2FaModel.ReturnUrl = safeReturnUrl;

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        if (!MfaPrincipal.HasState(User, MfaClaimValues.MfaInProgress))
            return RedirectToPage(LoginPageName);

        var pendingUser = await signInManager.GetTwoFactorAuthenticationUserAsync();
        if (pendingUser == null)
        {
            var principal = User;
            AuthAuditLogging.LogSignInFailure(signInManager.Logger, principal,
                HttpContext.RequestServices?.GetService<AuthenticationClaimConfig>(),
                "TwoFactor", "missing_two_factor_session", httpContext: HttpContext);
            OnChallengeEnded();
            await IdentityMfaPolicy.SignOutBrowserAsync(HttpContext, signInManager);
            signInManager.LogIdentityEvent(principal, HostingLogEvents.IdentityRevocation, "forced",
                "expired_two_factor_sign_out", LogLevel.Warning, HttpContext);
            return RedirectToPage(LoginPageName);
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
            OnChallengeEnded();

            var targetReturnUrl = !string.IsNullOrEmpty(Login2FaModel.ReturnUrl) ? Login2FaModel.ReturnUrl : returnUrl;
            // ReturnUrl is already a browser URL, including any deployment prefix.
            return Url.IsLocalUrl(targetReturnUrl)
                ? LocalRedirect(targetReturnUrl)
                : RedirectToPage(HomePageName);
        }

        return await HandleFailureAsync(pendingUser, result);
    }

    private async Task<IdentitySignInResult?> VerifyCodeAsync()
    {
        if (Login2FaModel.UseRecoveryCode)
            return await signInManager.TwoFactorRecoveryCodeSignInAsync(Login2FaModel.TwoFactorCode.Trim());

        var authenticatorCode = IdentityMfaPolicy.NormalizeAuthenticatorCode(Login2FaModel.TwoFactorCode);
        if (authenticatorCode.Length != 6 || !authenticatorCode.All(char.IsAsciiLetterOrDigit))
        {
            ModelState.AddModelError($"{nameof(Login2FaModel)}.{nameof(Login2FaModel.TwoFactorCode)}",
                "Enter a 6-character authenticator code, or select \"Use a recovery code\".");
            return null;
        }

        return await signInManager.TwoFactorAuthenticatorSignInAsync(
            authenticatorCode, Login2FaModel.RememberMe, rememberClient: false);
    }

    private async Task<IActionResult> HandleFailureAsync(TUser pendingUser, IdentitySignInResult result)
    {
        if (result.IsLockedOut)
        {
            OnChallengeEnded();
            await IdentityMfaPolicy.SignOutBrowserAsync(HttpContext, signInManager);
            await signInManager.LogIdentityEventAsync(pendingUser, HostingLogEvents.IdentityRevocation, "forced",
                "lockout_sign_out", LogLevel.Warning, HttpContext);
            return RedirectToPage(LockoutPageName);
        }

        if (signInManager is not DrnSignInManager<TUser>)
        {
            var stage = Login2FaModel.UseRecoveryCode ? "RecoveryCode" : "Authenticator";
            await signInManager.LogSignInResultFailureAsync(pendingUser, stage, result, HttpContext);
        }

        ModelState.AddModelError(string.Empty, Login2FaModel.UseRecoveryCode ? "Invalid recovery code." : "Invalid authenticator code.");

        OnInvalidCode();
        return Page();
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
