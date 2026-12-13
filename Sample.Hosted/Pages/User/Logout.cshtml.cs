using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using Microsoft.AspNetCore.Identity;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
[IdentityLogoutPage]
public class LogoutModel(SignInManager<SampleUser> signInManager) : PageModel
{
    public IActionResult OnGet()
    {
        if (!(User.Identity?.IsAuthenticated ?? false))
            return RedirectToPage(Get.Page.Root.HomeAnonymous);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        LoginWith2Fa.ResetInvalidCodeAttempts(HttpContext);
        if (User.Identity?.IsAuthenticated ?? false)
        {
            var principal = User;
            await signInManager.SignOutAsync();
            if (signInManager is not DrnSignInManager<SampleUser>)
                signInManager.LogIdentityEvent(principal, HostingLogEvents.IdentityRevocation, "completed", "sign_out",
                    LogLevel.Information, HttpContext);
        }
        return RedirectToPage(Get.Page.Root.HomeAnonymous);
    }
}
