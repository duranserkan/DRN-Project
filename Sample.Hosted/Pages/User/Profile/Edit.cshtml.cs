using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using Microsoft.AspNetCore.Identity;
using Sample.Application.Services.SampleIdentity;
using Sample.Hosted.Extensions;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Hosted.Pages.User.Profile;

[Authorize]
public class ProfileEditModel(IUserProfileService service, SignInManager<SampleUser> signInManager)
    : PageModel
{
    [BindProperty] public UserProfileEditModel Input { get; set; } = new();

    public async Task<IActionResult> OnGetAsync()
    {
        Input = await service.GetUserProfileEditModelAsync(User);
        Input.SlimUI = Get.Claim.Profile.SlimUi;

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        var result = await service.UpdateUserAsync(Input, User);

        if (!result.IdentityResult.Succeeded)
        {
            this.AddIdentityErrors(result.IdentityResult);
            return Page();
        }

        if (result.RequiresNewSignIn)
        {
            await signInManager.SignOutAsync();
            await signInManager.LogIdentityEventAsync(result.IdentityUser, HostingLogEvents.IdentityRevocation, "forced",
                "phone_number_changed", LogLevel.Information, HttpContext);
            TempData[Get.TempDataKeys.StatusMessage] = "Your profile has been updated. Sign in again because your phone number changed.";
            return RedirectToPage(Get.Page.User.Login);
        }

        await signInManager.RefreshSignInAsync(result.IdentityUser);

        TempData[Get.TempDataKeys.StatusMessage] = "Your profile has been updated";

        return RedirectToPage(Get.Page.User.Profile.Details);
    }
}
