using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Identity;
using Sample.Hosted.Extensions;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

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
        ViewData[Get.ViewDataKeys.ReturnUrl] = safeReturnUrl;

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        if (!MfaPrincipal.HasState(User, MfaClaimValues.MfaInProgress))
            return RedirectToPage(Get.Page.User.Login);

        var pendingUser = await signInManager.GetTwoFactorAuthenticationUserAsync();
        if (pendingUser == null)
        {
            ResetInvalidCodeAttempts(HttpContext);
            await signInManager.SignOutAsync();
            return RedirectToPage(Get.Page.User.Login);
        }

        if (signInManager.UserManager.GetUserId(User) != await signInManager.UserManager.GetUserIdAsync(pendingUser))
            return Forbid(IdentityConstants.ApplicationScheme);

        if (!ModelState.IsValid)
            return Page();

        var authenticatorCode = Login2FaModel.TwoFactorCode.Replace(" ", string.Empty).Replace("-", string.Empty);
        var result = await signInManager.TwoFactorAuthenticatorSignInAsync(authenticatorCode, Login2FaModel.RememberMe, rememberClient: false);
        if (result.Succeeded)
        {
            ResetInvalidCodeAttempts(HttpContext);

            var targetReturnUrl = !string.IsNullOrEmpty(Login2FaModel.ReturnUrl) ? Login2FaModel.ReturnUrl : returnUrl;
            // ReturnUrl is already a browser URL, including any deployment prefix.
            return Url.IsLocalUrl(targetReturnUrl)
                ? LocalRedirect(targetReturnUrl)
                : RedirectToPage(Get.Page.Root.Home);
        }

        if (result.IsLockedOut)
        {
            ResetInvalidCodeAttempts(HttpContext);
            await signInManager.SignOutAsync();
            return RedirectToPage(Get.Page.User.Lockout);
        }

        ModelState.AddModelError(string.Empty, "Invalid authenticator code.");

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
    [StringLength(7, ErrorMessage = "The {0} must be at least {2} and at most {1} characters long.", MinimumLength = 6)]
    [DataType(DataType.Text)]
    [Display(Name = "Authenticator code")]
    [Sensitive]
    public string TwoFactorCode { get; init; } = string.Empty;

    [Display(Name = "Remember me?")]
    public bool RememberMe { get; set; }
}
