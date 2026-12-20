using DRN.Framework.Hosting.Identity;
using Microsoft.AspNetCore.Identity;
using Sample.Application.Services.SampleIdentity;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Hosted.Pages.User.Profile;

[Authorize]
public class ProfileEditModel(IUserProfileService service, SignInManager<SampleUser> signInManager)
    : PageModel
{
    [BindProperty, FromForm] public UserProfileEditModel Input { get; set; } = new();

    public async Task<IActionResult> OnGetAsync()
    {
        Input = await service.GetUserProfileEditModelAsync(User);
        Input.SlimUI = Get.Claim.Profile.SlimUi;

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.ContainsKey($"{nameof(Input)}.{nameof(UserProfileEditModel.SlimUI)}"))
            return BadRequest("The profile form is incomplete. Reload the page and try again.");

        if (!ModelState.IsValid)
            return Page();

        var result = await service.UpdateUserAsync(Input, User);

        if (!result.IdentityResult.Succeeded)
            return this.PageWithIdentityErrors(result.IdentityResult);

        if (result.RequiresNewSignIn)
        {
            await signInManager.SignOutForRevocationAsync(result.IdentityUser, "phone_number_changed", LogLevel.Information, HttpContext);
            TempData[Get.TempDataKeys.StatusMessage] = "Your profile has been updated. Sign in again because your phone number changed.";
            return RedirectToPage(Get.Page.User.Login);
        }

        await signInManager.RefreshSignInAsync(result.IdentityUser);

        TempData[Get.TempDataKeys.StatusMessage] = "Your profile has been updated";

        return RedirectToPage(Get.Page.User.Profile.Details);
    }
}
