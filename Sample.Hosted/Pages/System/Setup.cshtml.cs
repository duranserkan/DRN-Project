using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;
using Sample.Hosted.Identity;

namespace Sample.Hosted.Pages.System;

[AllowAnonymous]
public class SetupModel(InitialAdminRegistration initialAdmin) : PageModel
{
    [BindProperty, Required, IdentityEmailAddress, StringLength(IdentityApiHelper.MaxEmailLength), Personal, PersonalData]
    public string Email { get; set; } = string.Empty;

    public async Task<IActionResult> OnGetAsync() =>
        await initialAdmin.IsOpenAsync(HttpContext.RequestAborted) ? Page() : RedirectToPage(Get.Page.Root.Home);

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();
        if (IdentityEmailDelivery.ReserveCallerAdmission(HttpContext) == IdentityEmailAdmission.QueueUnavailable)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        await initialAdmin.TrySendInstructionsAsync(HttpContext, Email);
        TempData[Get.TempDataKeys.StatusMessage] = InitialAdminRegistration.Acknowledgement;
        return RedirectToPage(Get.Page.User.Login);
    }
}
