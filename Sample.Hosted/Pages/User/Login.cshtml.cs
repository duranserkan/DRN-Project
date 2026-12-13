using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using IdentitySignInResult = Microsoft.AspNetCore.Identity.SignInResult;
using Sample.Hosted.Extensions;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
[IdentityLoginPage]
public class LoginModel(
    SignInManager<SampleUser> signInManager,
    UserManager<SampleUser> userManager,
    IOptions<AuthorizationOptions> authorizationOptions,
    TimeProvider timeProvider,
    AuthenticationClaimConfig claimConfig) : PageModel
{
    private const string PrimaryFactorStage = "Password";

    [BindProperty]
    public LoginInput Input { get; set; } = new();

    public IActionResult OnGet(string? returnUrl = null)
    {
        if (HasSatisfiedLoginPolicy())
            return RedirectToPage(Get.Page.Root.Home);

        Input = new LoginInput
        {
            ReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : string.Empty
        };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        var user = await userManager.FindByEmailAsync(Input.Email);
        if (user == null)
            return await FailLoginAsync(user: null, PrimaryFactorStage, "unknown_account");

        if (!await signInManager.CanSignInAsync(user))
            return await HandleDisallowedSignInAsync(user);

        var enforceMfa = MfaAuthorization.IsMfaEnforced(authorizationOptions.Value);
        if (enforceMfa && !await userManager.GetTwoFactorEnabledAsync(user))
            return await BeginAuthenticatorSetupAsync(user);

        var result = await signInManager.PasswordSignInAsync(user, Input.Password, Input.RememberMe, lockoutOnFailure: true);
        if (result.IsLockedOut)
            return RedirectToPage(Get.Page.User.Lockout);
        if (result.Succeeded)
            return await CompletePasswordLoginAsync(user, enforceMfa);
        if (!result.RequiresTwoFactor)
            return await FailLoginAsync(user, result);

        await signInManager.SignInAsync(user, PageModelExtensions.CreatePartialMfaCookieProperties(timeProvider), MfaClaimValues.MfaInProgress);

        Input.ReturnUrl = Url.IsLocalUrl(Input.ReturnUrl) ? Input.ReturnUrl : string.Empty;
        return RedirectToPage(Get.Page.User.LoginWith2Fa, new { Input.ReturnUrl, Input.RememberMe });
    }

    private async Task<IActionResult> BeginAuthenticatorSetupAsync(SampleUser user)
    {
        var passwordCheck = await signInManager.CheckPasswordSignInAsync(user, Input.Password, lockoutOnFailure: true);
        if (passwordCheck.IsLockedOut)
            return RedirectToPage(Get.Page.User.Lockout);
        if (!passwordCheck.Succeeded)
            return await FailLoginAsync(user, passwordCheck);

        return await this.RedirectToEnableAuthenticator(signInManager, user, timeProvider);
    }

    private async Task<IActionResult> CompletePasswordLoginAsync(SampleUser user, bool enforceMfa)
    {
        if (!enforceMfa)
            return Url.IsLocalUrl(Input.ReturnUrl) ? LocalRedirect(Input.ReturnUrl) : RedirectToPage(Get.Page.Root.Home);

        await signInManager.LogSignInFailureAsync(user, "TwoFactor", "mfa_required", HttpContext);
        await signInManager.SignOutAsync();
        await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "forced",
            "mfa_required_sign_out", LogLevel.Warning, HttpContext);
        HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
        return ReturnInvalidAttempt();
    }

    private bool HasSatisfiedLoginPolicy()
    {
        if (User?.Identity?.IsAuthenticated != true)
            return false;

        var isMfaEnforced = MfaAuthorization.IsMfaEnforced(authorizationOptions.Value);
        return isMfaEnforced
            ? MfaPrincipal.IsCompleted(User, claimConfig)
            : !MfaPrincipal.IsRestricted(User);
    }

    private async Task<IActionResult> HandleDisallowedSignInAsync(SampleUser user)
    {
        if (await userManager.IsLockedOutAsync(user))
            return await RedirectToLockoutAsync(user);

        var passwordValid = await userManager.CheckPasswordAsync(user, Input.Password);
        if (!passwordValid)
            return await RecordInvalidPasswordAsync(user);

        await signInManager.LogSignInFailureAsync(user, PrimaryFactorStage, "not_allowed", HttpContext);

        var signIn = signInManager.Options.SignIn;
        List<string> missingConfirmations = [];
        if (!await userManager.IsEmailConfirmedAsync(user))
        {
            var address = await userManager.GetEmailAsync(user);
            var admission = IdentityEmailDelivery.QueueRegistrationInstructions<SampleUser>(HttpContext, address ?? string.Empty,
                Get.Endpoint.User.Identity.RegisterController.ConfirmEmail);
            if (admission != IdentityEmailAdmission.Acknowledged)
                return HandleUnacknowledgedConfirmationEmail(admission);
            missingConfirmations.Add("email");
        }
        if (signIn.RequireConfirmedPhoneNumber && !await userManager.IsPhoneNumberConfirmedAsync(user))
            missingConfirmations.Add("phone number");

        var errorMessage = missingConfirmations.Count > 0
            ? $"Confirmation is required to log in. Please confirm your {string.Join(" and ", missingConfirmations)}."
            : "Sign-in is not allowed for this account.";
        ModelState.AddModelError(string.Empty, errorMessage);
        return Page();
    }

    private IActionResult HandleUnacknowledgedConfirmationEmail(IdentityEmailAdmission admission)
    {
        if (admission == IdentityEmailAdmission.QueueUnavailable)
        {
            const string detail = "We couldn't queue the confirmation email. Try signing in again later.";
            if (Request.Headers["HX-Request"] is ["true"])
            {
                ScopeContext.Problem.Detail = detail;
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            ModelState.AddModelError(string.Empty, detail);
            return Page();
        }

        ScopeContext.Log?.AddWarning("Confirmation email skipped because the stored address is missing or invalid.");
        ModelState.AddModelError(string.Empty, "We couldn't send a confirmation email for this account.");
        return Page();
    }

    private async Task<IActionResult> RecordInvalidPasswordAsync(SampleUser user)
    {
        if (userManager.SupportsUserLockout && await userManager.GetLockoutEnabledAsync(user))
        {
            var failed = await userManager.AccessFailedAsync(user);
            if (failed.Succeeded && await userManager.IsLockedOutAsync(user))
                return await RedirectToLockoutAsync(user);
        }

        return await FailLoginAsync(user, PrimaryFactorStage, "invalid_credentials");
    }

    private async Task<IActionResult> FailLoginAsync(SampleUser? user, string stage, string reason)
    {
        await signInManager.LogSignInFailureAsync(user, stage, reason, HttpContext);
        return ReturnInvalidAttempt();
    }

    private async Task<IActionResult> FailLoginAsync(SampleUser user, IdentitySignInResult result)
    {
        if (signInManager is not DrnSignInManager<SampleUser>)
            await signInManager.LogSignInResultFailureAsync(user, PrimaryFactorStage, result, HttpContext);
        return ReturnInvalidAttempt();
    }

    private async Task<IActionResult> RedirectToLockoutAsync(SampleUser user)
    {
        await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityAccountLockedOut,
            "locked_out", "account_locked_out", LogLevel.Warning, HttpContext);
        return RedirectToPage(Get.Page.User.Lockout);
    }

    private PageResult ReturnInvalidAttempt()
    {
        ModelState.AddModelError(string.Empty, "Invalid login attempt.");

        return Page();
    }
}

public class LoginInput
{
    // Preserve the form reader's existing 4 MiB limit for accounts registered with longer passwords.
    private const int MaxPasswordLength = 4 * 1024 * 1024;
    public string? ReturnUrl { get; set; }

    [Required]
    [StringLength(IdentityApiHelper.MaxEmailLength), IdentityEmailAddress]
    [Personal, PersonalData]
    public string Email { get; init; } = string.Empty;

    [Required]
    [DataType(DataType.Password)]
    [StringLength(MaxPasswordLength)]
    [Sensitive]
    public string Password { get; init; } = string.Empty;

    [Display(Name = "Remember me?")]
    public bool RememberMe { get; init; }
}
