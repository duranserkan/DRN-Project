using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Sample.Hosted.Pages.User;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Hosted.Extensions;

public static class PageModelExtensions
{
    public static readonly TimeSpan PartialMfaCookieLifetime = TimeSpan.FromMinutes(5);

    public static AuthenticationProperties CreatePartialMfaCookieProperties(TimeProvider timeProvider) => new()
    {
        AllowRefresh = false,
        ExpiresUtc = timeProvider.GetUtcNow().Add(PartialMfaCookieLifetime),
        IsPersistent = false
    };

    public static async Task<IActionResult> RedirectToEnableAuthenticator(
        this PageModel pageModel,
        SignInManager<SampleUser> signInManager,
        SampleUser user,
        TimeProvider timeProvider)
    {
        await signInManager.SignInAsync(user, CreatePartialMfaCookieProperties(timeProvider), MfaClaimValues.MfaSetupRequired);

        return pageModel.RedirectToPage(Get.Page.User.Management.EnableAuthenticator);
    }

    public static IActionResult ReturnPageWithUserRegisterErrors(this PageModel model, IdentityResult result)
    {
        foreach (var error in result.Errors)
            model.ModelState.AddModelError(string.Empty, error.Description);

        return model.Page();
    }

    public static IActionResult ReturnLogoutPage(this PageModel pageModel) => pageModel.RedirectToPage(Get.Page.User.Logout);

    internal static async Task<IActionResult> RegisterAndSendConfirmationAsync(this PageModel page, RegisterInput input,
        UserManager<SampleUser> users, IIdentityConfirmationService confirmation)
    {
        var user = new SampleUser { UserName = input.Email, Email = input.Email };
        var result = await users.CreateAsync(user, input.Password);
        if (!result.Succeeded) return page.ReturnPageWithUserRegisterErrors(result);

        var sent = await page.TrySendConfirmationEmailAsync(user, users, confirmation);
        page.TempData[Get.TempDataKeys.StatusMessage] = sent
            ? "Check your inbox and follow the confirmation link, then sign in."
            : "Your account was created. Sign in to retry the confirmation email.";
        return page.RedirectToPage(Get.Page.User.Login);
    }

    internal static async Task<bool> TrySendConfirmationEmailAsync(this PageModel page, SampleUser user,
        UserManager<SampleUser> users, IIdentityConfirmationService confirmation)
    {
        var address = await users.GetEmailAsync(user);
        if (string.IsNullOrEmpty(address))
        {
            ScopeContext.Log.AddWarning("Confirmation email skipped because the account has no stored email address.");
            return false;
        }

        try
        {
            await confirmation.SendConfirmationEmailAsync(user, users, page.HttpContext,
                Get.Endpoint.User.Identity.RegisterController.ConfirmEmail, address);
            return true;
        }
        catch (Exception) when (!page.HttpContext.RequestAborted.IsCancellationRequested)
        {
            // Transport errors can contain the recipient or the confirmation link.
            ScopeContext.Log.AddWarning("Identity confirmation email delivery failed.");
            return false;
        }
    }
}
