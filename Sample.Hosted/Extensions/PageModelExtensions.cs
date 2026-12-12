using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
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
        model.AddIdentityErrors(result);
        return model.Page();
    }

    internal static void AddIdentityErrors(this PageModel model, IdentityResult result)
    {
        foreach (var error in result.Errors)
            model.ModelState.AddModelError(string.Empty, error.Description);
    }

    public static IActionResult ReturnLogoutPage(this PageModel pageModel) => pageModel.RedirectToPage(Get.Page.User.Logout);
}
