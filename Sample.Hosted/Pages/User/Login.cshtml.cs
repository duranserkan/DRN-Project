using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using Sample.Hosted.Extensions;

namespace Sample.Hosted.Pages.User;

[AllowAnonymous]
public class LoginModel(
    SignInManager<SampleUser> signInManager,
    UserManager<SampleUser> userManager,
    IOptions<AuthorizationOptions> authorizationOptions,
    TimeProvider timeProvider,
    AuthenticationClaimConfig claimConfig,
    IIdentityConfirmationService confirmationService) : PageModel
{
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
            return ReturnInvalidAttempt();

        if (!await signInManager.CanSignInAsync(user))
            return await HandleDisallowedSignInAsync(user);

        var enforceMfa = MfaAuthorization.IsMfaEnforced(authorizationOptions.Value);
        if (enforceMfa && !await userManager.GetTwoFactorEnabledAsync(user))
        {
            var passwordCheck = await signInManager.CheckPasswordSignInAsync(user, Input.Password, lockoutOnFailure: true);
            if (passwordCheck.IsLockedOut)
                return RedirectToPage(Get.Page.User.Lockout);
            if (!passwordCheck.Succeeded)
                return ReturnInvalidAttempt();

            return await this.RedirectToEnableAuthenticator(signInManager, user, timeProvider);
        }

        var result = await signInManager.PasswordSignInAsync(user, Input.Password, Input.RememberMe, lockoutOnFailure: true);
        if (result.IsLockedOut)
            return RedirectToPage(Get.Page.User.Lockout);
        if (result.Succeeded)
        {
            if (!enforceMfa)
                return Url.IsLocalUrl(Input.ReturnUrl) ? LocalRedirect(Input.ReturnUrl) : RedirectToPage(Get.Page.Root.Home);

            await signInManager.SignOutAsync();
            HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
            return ReturnInvalidAttempt();
        }
        if (!result.RequiresTwoFactor)
            return ReturnInvalidAttempt();

        await signInManager.SignInAsync(user, PageModelExtensions.CreatePartialMfaCookieProperties(timeProvider), MfaClaimValues.MfaInProgress);

        Input.ReturnUrl = Url.IsLocalUrl(Input.ReturnUrl) ? Input.ReturnUrl : string.Empty;
        return RedirectToPage(Get.Page.User.LoginWith2Fa, new { Input.ReturnUrl, Input.RememberMe });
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
            return RedirectToPage(Get.Page.User.Lockout);

        var passwordValid = await userManager.CheckPasswordAsync(user, Input.Password);
        if (!passwordValid)
        {
            if (userManager.SupportsUserLockout && await userManager.GetLockoutEnabledAsync(user))
            {
                var accessFailedResult = await userManager.AccessFailedAsync(user);
                if (accessFailedResult.Succeeded && await userManager.IsLockedOutAsync(user))
                    return RedirectToPage(Get.Page.User.Lockout);
            }

            return ReturnInvalidAttempt();
        }

        var signIn = signInManager.Options.SignIn;
        List<string> missingConfirmations = [];
        if ((signIn.RequireConfirmedAccount || signIn.RequireConfirmedEmail) && !await userManager.IsEmailConfirmedAsync(user))
        {
            if (!await this.TrySendConfirmationEmailAsync(user, userManager, confirmationService))
            {
                ModelState.AddModelError(string.Empty, "We couldn't send the confirmation email. Try signing in again to retry delivery.");
                return Page();
            }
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

    private PageResult ReturnInvalidAttempt()
    {
        ModelState.AddModelError(string.Empty, "Invalid login attempt.");

        return Page();
    }
}

public class LoginInput
{
    public string? ReturnUrl { get; set; }

    [Required]
    [EmailAddress]
    [Personal, PersonalData]
    public string Email { get; init; } = null!;

    [Required]
    [DataType(DataType.Password)]
    [Sensitive]
    public string Password { get; init; } = null!;

    [Display(Name = "Remember me?")]
    public bool RememberMe { get; init; }
}
