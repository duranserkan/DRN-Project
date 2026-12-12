using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using DRN.Framework.Hosting.Identity;
using Microsoft.AspNetCore.Identity;
using Sample.Hosted.Extensions;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Hosted.Pages.User;

public class LoginWith2Fa(SignInManager<SampleUser> signInManager) : LoginWith2FaPageModel<SampleUser>(signInManager)
{
    private const string InvalidCodeAttempts = nameof(InvalidCodeAttempts);

    protected override string LoginPageName => Get.Page.User.Login;
    protected override string LockoutPageName => Get.Page.User.Lockout;
    protected override string HomePageName => Get.Page.Root.Home;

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
