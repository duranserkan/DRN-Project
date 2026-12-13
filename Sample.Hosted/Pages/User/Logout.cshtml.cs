using DRN.Framework.Hosting.Identity;
using Microsoft.AspNetCore.Identity;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
[IdentityLogoutPage]
public class LogoutModel(SignInManager<SampleUser> signInManager) : PageModel
{
    public IActionResult OnGet()
    {
        if (User.Identity?.IsAuthenticated != true)
            return RedirectToPage(Get.Page.Root.HomeAnonymous);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        LoginWith2Fa.ResetInvalidCodeAttempts(HttpContext);
        if (User.Identity?.IsAuthenticated == true)
            await signInManager.SignOutAsync();
        return RedirectToPage(Get.Page.Root.HomeAnonymous);
    }
}
