using Sample.Hosted.Extensions;
using Sample.Hosted.Identity;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
public class RegisterModel(InitialAdminRegistration initialAdmin) : PageModel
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

        var result = await initialAdmin.RegisterAsync(HttpContext, Input.Email, Input.Password);
        if (!result.Succeeded) return this.ReturnPageWithUserRegisterErrors(result);

        TempData[Get.TempDataKeys.StatusMessage] = InitialAdminRegistration.RegistrationAcknowledgement;
        return RedirectToPage(Get.Page.User.Login);
    }
}
