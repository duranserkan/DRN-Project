using DRN.Framework.Hosting.Identity.Services;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using Sample.Hosted.Extensions;
using Sample.Hosted.Pages.User;

namespace Sample.Hosted.Pages.System;

[AllowAnonymous]
public class SetupModel(
    UserManager<SampleUser> userManager,
    IUserAdminRepository userAdminRepository,
    IIdentityConfirmationService confirmationService) : PageModel
{
    [BindProperty] public RegisterInput Input { get; set; } = new();

    public async Task<IActionResult> OnGetAsync()
    {
        var adminUserExists = await userAdminRepository.AnySystemAdminExistsAsync();
        if (adminUserExists)
            return RedirectToPage(Get.Page.Root.Home);

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();

        var adminUserExists = await userAdminRepository.AnySystemAdminExistsAsync();
        if (adminUserExists)
            return RedirectToPage(Get.Page.Root.Home);

        var user = new SampleUser { UserName = Input.Email, Email = Input.Email };
        var result = await userAdminRepository.CreateSystemAdminForInitialSetup(user, Input.Password);
        if (!result.Succeeded)
            return this.ReturnPageWithUserRegisterErrors(result);

        // Setup can promote an existing account with this email, so continue with the persisted user.
        var admin = await userManager.FindByEmailAsync(Input.Email) ?? user;
        if (!await userManager.IsEmailConfirmedAsync(admin))
            return await this.RedirectToLoginAfterConfirmationEmailAsync(admin, userManager, confirmationService);

        TempData[Get.TempDataKeys.StatusMessage] = "Initial setup is complete. Sign in to continue.";
        return RedirectToPage(Get.Page.User.Login);
    }
}
