using DRN.Framework.Hosting.Identity.Services;
using Microsoft.AspNetCore.Identity;
using Sample.Hosted.Extensions;
using Sample.Hosted.Identity;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
public class RegisterModel(
    UserManager<SampleUser> userManager,
    IIdentityConfirmationService confirmationService, InitialAdminRegistration initialAdmin)
    : PageModel
{
    [BindProperty] public RegisterInput Input { get; set; } = new();

    public void OnGet()
    {
        // Intentionally empty: GET request renders registration form.
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        if (await initialAdmin.TrySendInstructionsAsync(HttpContext, Input.Email))
        {
            TempData[Get.TempDataKeys.StatusMessage] = InitialAdminRegistration.Acknowledgement;
            return RedirectToPage(Get.Page.User.Login);
        }
        return await this.RegisterAndSendConfirmationAsync(Input, userManager, confirmationService);
    }
}
