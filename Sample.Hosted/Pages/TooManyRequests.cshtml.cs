using System.Globalization;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;

namespace Sample.Hosted.Pages;

public class TooManyRequestsModel : TooManyRequestsPageModel
{
    public string PageTitle { get; private set; } = "Too many attempts";
    public string WaitText { get; private set; } = "Wait one minute";
    public string DetailText { get; private set; } = "before trying again.";
    public string ReturnLabel { get; private set; } = "Return to page";
    public bool ShowReturnLink => !string.IsNullOrEmpty(ReturnPath) &&
                                  !string.Equals(SourcePage, Get.Page.Root.HomeAnonymous, StringComparison.OrdinalIgnoreCase);

    protected override void OnInitialize()
    {
        WaitText = RetryAfterSeconds switch
        {
            1 => "Wait 1 second",
            > 1 => string.Create(CultureInfo.InvariantCulture, $"Wait {RetryAfterSeconds.Value} seconds"),
            _ => "Wait one minute"
        };

        var isPasswordReset = string.Equals(SourcePage, Get.Page.User.ResetPassword, StringComparison.OrdinalIgnoreCase);
        if (isPasswordReset || string.Equals(SourcePage, Get.Page.User.ConfirmEmail, StringComparison.OrdinalIgnoreCase))
        {
            DetailText = isPasswordReset
                ? "before reopening the password link in your email."
                : "before reopening the confirmation link in your email.";
            ReturnPath = null;
            return;
        }

        (PageTitle, DetailText, ReturnLabel) = GetPageCopy(SourcePage);
    }

    private readonly record struct PageCopy(string Title, string Detail, string ReturnLabel);

    private static PageCopy GetPageCopy(string? sourcePage)
    {
        if (string.Equals(sourcePage, Get.Page.User.Login, StringComparison.OrdinalIgnoreCase))
            return new("Log in", "before trying to sign in again.", "Return to sign in");
        if (string.Equals(sourcePage, Get.Page.User.LoginWith2Fa, StringComparison.OrdinalIgnoreCase))
            return new("Two-Factor Authentication", "before submitting another verification code.", "Return to two-factor verification");
        if (string.Equals(sourcePage, Get.Page.User.Management.EnableAuthenticator, StringComparison.OrdinalIgnoreCase))
            return new("Authenticator setup", "before submitting another verification code.", "Return to authenticator setup");
        if (string.Equals(sourcePage, Get.Page.User.Register, StringComparison.OrdinalIgnoreCase))
            return new("Register", "before trying to register again.", "Return to registration");
        if (string.Equals(sourcePage, Get.Page.User.ForgotPassword, StringComparison.OrdinalIgnoreCase))
            return new("Forgot password", "before requesting another password reset link.", "Return to forgot password");
        if (string.Equals(sourcePage, Get.Page.User.ResendConfirmationEmail, StringComparison.OrdinalIgnoreCase))
            return new("Resend setup email", "before requesting another setup email.", "Return to resend setup email");
        if (string.Equals(sourcePage, Get.Page.System.Setup, StringComparison.OrdinalIgnoreCase))
            return new("Initial Setup", "before trying setup again.", "Return to initial setup");

        return new("Too many attempts", "before trying again.", "Return to page");
    }
}
