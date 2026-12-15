using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Hosting.RateLimiting;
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
[IdentityRequest]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public abstract class LoginWith2FaPageModel<TUser>(SignInManager<TUser> signInManager) : PageModel where TUser : class
{
    protected virtual string LoginPageName => IdentityPageModelExtensions.ResolveDiscoveredPageName(
        this, static routes => routes?.LoginPageName, nameof(LoginPageName), "marked with [IdentityLoginPage]");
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

        var malformedAuthenticator = !Login2FaModel.UseRecoveryCode && !string.IsNullOrEmpty(Login2FaModel.TwoFactorCode) &&
                                     Login2FaModel.TwoFactorCode.Length is < TotpUtils.DefaultDigits or > IIdentityMfaSecretProtector.MaxRecoveryCodeLength;
        if (!ModelState.IsValid && !malformedAuthenticator)
            return Page();

        var result = await VerifyCodeAsync();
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

    private Task<IdentitySignInResult> VerifyCodeAsync() => Login2FaModel.UseRecoveryCode
        ? signInManager.TwoFactorRecoveryCodeSignInAsync(Login2FaModel.TwoFactorCode.Trim())
        : DrnAuthenticatorTokenProvider<TUser>.SignInAsync(signInManager, Login2FaModel.TwoFactorCode, Login2FaModel.RememberMe, rememberClient: false);

    private async Task<IActionResult> HandleFailureAsync(TUser pendingUser, IdentitySignInResult result)
    {
        if (result is UnavailableSignInResult) return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (result.IsLockedOut)
        {
            OnChallengeEnded();
            await IdentityMfaPolicy.SignOutBrowserAsync(HttpContext, signInManager, pendingUser, "lockout_sign_out");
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
    [StringLength(IIdentityMfaSecretProtector.MaxRecoveryCodeLength, MinimumLength = TotpUtils.DefaultDigits)]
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
