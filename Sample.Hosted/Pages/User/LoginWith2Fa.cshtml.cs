using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Hosted.Pages.User;

public class LoginWith2Fa(SignInManager<SampleUser> signInManager) : LoginWith2FaPageModel<SampleUser>(signInManager)
{
    private const string InvalidCodeAttempts = nameof(InvalidCodeAttempts);

    protected override string LoginPageName => Get.Page.User.Login;
    protected override string LockoutPageName => Get.Page.User.Lockout;
    protected override string HomePageName => Get.Page.Root.Home;

    [Sensitive] public AuthenticatorRecoveryResult? Replacement { get; private set; }

    public async Task<IActionResult> OnPostRecoverAsync([FromServices] AuthenticatorRecovery<SampleUser> recovery,
        [FromForm] string? recoveryCode)
    {
        // The normal sign-in form has its own required verification code.
        ModelState.Clear();
        Replacement = await recovery.RedeemAsync(recoveryCode?.Trim() ?? string.Empty);
        return RecoveryPage();
    }

    public async Task<IActionResult> OnPostReplaceAsync([FromServices] AuthenticatorRecovery<SampleUser> recovery,
        [FromForm] string? recoveryTicket, [FromForm] string? replacementCode)
    {
        ModelState.Clear();
        Replacement = await recovery.ReplaceAsync(recoveryTicket ?? string.Empty, replacementCode ?? string.Empty);
        if (!Replacement.LockedOut && Replacement.Status != AuthenticatorRecoveryStatus.Replaced) return RecoveryPage();

        OnChallengeEnded();
        if (Replacement.LockedOut) return RedirectToPage(LockoutPageName);

        TempData[Get.TempDataKeys.StatusMessage] = "Authenticator replaced. Wait for the next code to log in, then generate new recovery codes.";
        return RedirectToPage(LoginPageName);
    }

    private IActionResult RecoveryPage()
    {
        if (Replacement?.Status == AuthenticatorRecoveryStatus.Unavailable)
        {
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            ModelState.AddModelError(string.Empty, Replacement.Ticket != null
                ? "We couldn't save the replacement. Enter a code from your new authenticator to try again."
                : "We couldn't confirm the replacement. Log in again. If you still need a replacement, ask your administrator for a new email code.");
        }
        else if (Replacement?.Status == AuthenticatorRecoveryStatus.Rejected)
            ModelState.AddModelError(string.Empty, Replacement.Ticket != null
                ? "Try the next code from your new authenticator."
                : "Unable to verify the replacement. Check the email code or ask your administrator for a new one.");
        return Page();
    }

    protected override void OnChallengeEnded() => ResetInvalidCodeAttempts(HttpContext);

    protected override void OnInvalidCode()
    {
        if (TrackInvalidCodeAttempt(HttpContext) > 1)
            ModelState.AddModelError(string.Empty, "Invalid code again? Try logging out and back in.");
    }

    public static int TrackInvalidCodeAttempt(HttpContext context)
    {
        var count = ReadInvalidCodeAttempts(context);
        var updatedCount = count + 1;

        context.Response.Cookies.Append(
            InvalidCodeAttempts,
            updatedCount.ToString(CultureInfo.InvariantCulture),
            CreateInvalidCodeAttemptsCookieOptions(context, IdentityMfaPolicy.PartialMfaLifetime));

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
