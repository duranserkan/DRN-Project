using DRN.Framework.Hosting.Identity.Services;
using Microsoft.AspNetCore.Identity;
using Sample.Hosted.Extensions;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
public class RegisterModel(
    UserManager<SampleUser> userManager,
    IIdentityConfirmationService confirmationService)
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

        return await this.RegisterAndSendConfirmationAsync(Input, userManager, confirmationService);
    }
}
