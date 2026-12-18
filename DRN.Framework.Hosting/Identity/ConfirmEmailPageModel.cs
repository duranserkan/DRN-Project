using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Previews an emailed link on GET. Only an antiforgery-protected form submission can confirm it.</summary>
[AllowAnonymous]
[IdentityRequest]
[ConfirmationEmailQuery]
[EmailLinkAntiforgery]
public abstract class ConfirmEmailPageModel<TUser> : PageModel where TUser : class
{
    [Personal] public string UserId { get; private set; } = string.Empty;
    [Sensitive] public string Code { get; private set; } = string.Empty;
    [Personal] public string? ChangedEmail { get; private set; }

    /// <summary>Set when the form itself must display the outcome instead of a result page or redirect.</summary>
    public bool? Confirmed { get; private set; }

    public IActionResult OnGet([FromQuery] string userId, [FromQuery] string code, [FromQuery] string? changedEmail)
    {
        if (!ModelState.IsValid || string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(code) ||
            (Request.Query.ContainsKey(nameof(changedEmail)) && string.IsNullOrWhiteSpace(changedEmail)))
            return BadRequest();

        UserId = userId;
        Code = code;
        ChangedEmail = changedEmail;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync([FromForm] string userId, [FromForm] string code, [FromForm] string? changedEmail)
    {
        var hasChangedEmail = ModelState.ContainsKey(nameof(changedEmail));
        if (!ModelState.IsValid || string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(code) ||
            (hasChangedEmail && string.IsNullOrWhiteSpace(changedEmail)))
            return BadRequest();

        var signIn = HttpContext.RequestServices.GetRequiredService<SignInManager<TUser>>();
        var outcome = await IdentityEmailConfirmation.ApplyAsync(HttpContext, signIn, userId, code, changedEmail,
            hasChangedEmail, ConfirmAccountEmailAsync);
        var status = outcome.Confirmed ? StatusCodes.Status200OK : StatusCodes.Status401Unauthorized;
        try
        {
            var views = HttpContext.RequestServices.GetRequiredService<IdentityConfirmationViews>();
            if (await views.RenderResultAsync(HttpContext, status, outcome.IsAddressChange) is { } result)
                return result;
        }
        catch (Exception) when (outcome.Confirmed && !HttpContext.RequestAborted.IsCancellationRequested)
        {
            await signIn.LogIdentityEventAsync(outcome.User, HostingLogEvents.IdentityRecovery,
                "failed", "confirmation_view_failed", LogLevel.Warning, HttpContext);
        }

        // A committed confirmation cannot be retried. Never redisplay its posted credentials.
        ModelState.Clear();
        Confirmed = outcome.Confirmed;
        Response.StatusCode = status;
        return Page();
    }

    /// <summary>Override to apply the same registration policy as the application's registration controller.</summary>
    protected virtual Task<IdentityResult> ConfirmAccountEmailAsync(UserManager<TUser> users, TUser user, string code, string? changedEmail) =>
        IdentityEmailConfirmation.ConfirmAccountEmailAsync(HttpContext, users, user, code, changedEmail);
}
