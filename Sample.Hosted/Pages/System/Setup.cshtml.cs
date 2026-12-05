using DRN.Framework.Hosting.Identity.Services;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Extensions;
using Sample.Hosted.Pages.User;
using Sample.Hosted.Settings;

namespace Sample.Hosted.Pages.System;

[AllowAnonymous]
public class SetupModel(IdentityConfig config, IUserAdminRepository admins, UserManager<SampleUser> users,
    IIdentityConfirmationService confirmation) : PageModel
{
    [BindProperty] public RegisterInput Input { get; set; } = new();

    public async Task<IActionResult> OnGetAsync() =>
        await IsSetupOpenAsync() ? Page() : RedirectToPage(Get.Page.Root.Home);

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await IsSetupOpenAsync()) return RedirectToPage(Get.Page.Root.Home);
        if (!ModelState.IsValid) return Page();
        if (!config.IsInitialAdminEmail(Input.Email))
        {
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.Email)}", "Use the administrator email configured for this site.");
            return Page();
        }

        if (await users.FindByEmailAsync(Input.Email) != null) return RedirectToPage(Get.Page.User.Login);
        return await this.RegisterAndSendConfirmationAsync(Input, users, confirmation);
    }

    private async Task<bool> IsSetupOpenAsync() =>
        !string.IsNullOrWhiteSpace(config.InitialSystemAdminEmail) && !await admins.IsInitialSetupCompleteAsync();
}
