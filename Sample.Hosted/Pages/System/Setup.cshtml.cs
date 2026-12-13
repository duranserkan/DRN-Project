using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;
using Sample.Hosted.Identity;

namespace Sample.Hosted.Pages.System;

[AllowAnonymous]
[IdentityRequest]
public class SetupModel(InitialAdminRegistration initialAdmin) : PageModel
{
    [BindProperty, FromForm, Required, IdentityEmailAddress, StringLength(IdentityApiHelper.MaxEmailLength), Personal, PersonalData]
    public string Email { get; set; } = string.Empty;

    public async Task<IActionResult> OnGetAsync() =>
        await initialAdmin.IsOpenAsync(HttpContext.RequestAborted) ? Page() : RedirectToPage(Get.Page.Root.Home);

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid) return Page();
        using var reservation = IdentityEmailDelivery.ReserveRegistration(HttpContext);
        if (reservation.Admission == IdentityEmailAdmission.QueueUnavailable)
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (!reservation.Suppressed) await initialAdmin.TrySendInstructionsAsync(HttpContext, Email);
        TempData[Get.TempDataKeys.StatusMessage] = InitialAdminRegistration.Acknowledgement;
        return RedirectToPage(Get.Page.User.Login);
    }
}
