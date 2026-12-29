using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

/// <summary>
/// Reusable Razor Page model for email-and-password sign-in with DRN MFA policies, lockout enforcement,
/// timing-consistent hashing, confirmation email resends, and audit logging.
/// </summary>
[AllowAnonymous]
[IdentityLoginPage]
[IdentityRequest]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public abstract class LoginPageModel<TUser>(
    SignInManager<TUser> signInManager,
    IOptions<AuthorizationOptions> authorizationOptions,
    TimeProvider timeProvider,
    AuthenticationClaimConfig claimConfig) : PageModel where TUser : class
{
    protected abstract string HomePageName { get; }
    protected virtual string? MfaSetupPageName => null;
    protected virtual string? MfaChallengePageName => null;

    [Sensitive(false, Justification = "Email confirmation endpoint descriptor.")]
    protected virtual ApiEndpoint? ConfirmationEndpoint => null;

    [BindProperty, FromForm]
    public LoginInput Input { get; set; } = new();

    /// <summary>Show a link to the Continue GET handler before rendering the credential form on external entry.</summary>
    public bool RequiresSameSiteEntry { get; private set; }

    public virtual IActionResult OnGet(string? returnUrl = null)
    {
        if (HasSatisfiedLoginPolicy())
            return RedirectToPage(HomePageName);

        // A Strict ticket omitted on the external GET can return on POST and invalidate an anonymous antiforgery token.
        RequiresSameSiteEntry = Request.Headers["Sec-Fetch-Site"] is [] or ["cross-site"];
        Input = new LoginInput
        {
            ReturnUrl = Url?.IsLocalUrl(returnUrl) == true ? returnUrl : string.Empty
        };
        return Page();
    }

    /// <summary>Resume a completed session at a local destination or show the login page for the current identity.</summary>
    public virtual IActionResult OnGetContinue(string? returnUrl = null)
    {
        if (HasSatisfiedLoginPolicy() && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);

        var result = OnGet(returnUrl);
        // A proxy may omit fetch metadata on both requests. Prompt only once in that case.
        if (Request.Headers["Sec-Fetch-Site"].Count == 0)
            RequiresSameSiteEntry = false;
        return result;
    }

    public virtual async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        var userManager = signInManager.UserManager;
        var user = await userManager.FindByEmailAsync(Input.Email);
        if (user == null)
        {
            IdentityApiHelper.PerformMissingAccountCheck(HttpContext, userManager);
            await signInManager.LogSignInFailureAsync(user: null, IdentityLoginDefaults.PrimaryFactorStage, "unknown_account", HttpContext);
            return ReturnInvalidAttempt();
        }

        if (!await signInManager.CanSignInAsync(user))
            return await HandleDisallowedSignInAsync(userManager, user);

        var enforceMfa = MfaAuthorization.IsMfaEnforced(authorizationOptions.Value);
        if (enforceMfa && !await userManager.GetTwoFactorEnabledAsync(user))
        {
            var passwordCheck = await IdentityApiHelper.RunPasswordAttemptAsync(HttpContext, signInManager, userManager, user,
                () => signInManager.CheckPasswordSignInAsync(user, Input.Password, lockoutOnFailure: true));
            if (!passwordCheck.Succeeded)
                return ReturnInvalidAttempt();

            return await this.RedirectToMfaSetupAsync(signInManager, user, timeProvider, MfaSetupPageName);
        }

        if (enforceMfa && signInManager is not DrnSignInManager<TUser> && await signInManager.IsTwoFactorClientRememberedAsync(user))
        {
            // The incoming cookie is still readable until the browser processes the deletion.
            await signInManager.ForgetTwoFactorClientAsync();
            IdentityApiHelper.PerformMissingAccountCheck(HttpContext, userManager, user);
            await signInManager.LogSignInFailureAsync(user, IdentityLoginDefaults.PrimaryFactorStage, "mfa_required", HttpContext);
            return ReturnInvalidAttempt();
        }

        var result = await IdentityApiHelper.RunPasswordAttemptAsync(HttpContext, signInManager, userManager, user,
            () => signInManager.PasswordSignInAsync(user, Input.Password, Input.RememberMe, lockoutOnFailure: true));
        if (ReferenceEquals(result, UnavailableSignInResult.AfterPasswordVerification))
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (result.Succeeded)
            return await HandlePasswordSignInSuccessAsync(user, enforceMfa);
        if (!result.RequiresTwoFactor)
            return ReturnInvalidAttempt();

        Input.ReturnUrl = Url?.IsLocalUrl(Input.ReturnUrl) == true ? Input.ReturnUrl : string.Empty;
        return await this.RedirectToMfaChallengeAsync(signInManager, user, timeProvider, MfaChallengePageName, Input.ReturnUrl, Input.RememberMe);
    }

    private async Task<IActionResult> HandlePasswordSignInSuccessAsync(TUser user, bool enforceMfa)
    {
        if (!enforceMfa)
            return Url?.IsLocalUrl(Input.ReturnUrl) == true ? LocalRedirect(Input.ReturnUrl) : RedirectToPage(HomePageName);

        await signInManager.LogSignInFailureAsync(user, "TwoFactor", "mfa_required", HttpContext);
        await signInManager.SignOutForRevocationAsync(user, "mfa_required_sign_out", LogLevel.Warning, HttpContext);
        return ReturnInvalidAttempt();
    }

    private bool HasSatisfiedLoginPolicy()
    {
        if (User?.Identity?.IsAuthenticated != true)
            return false;

        return MfaAuthorization.IsMfaEnforced(authorizationOptions.Value)
            ? MfaPrincipal.IsCompleted(User, claimConfig)
            : !MfaPrincipal.IsRestricted(User);
    }

    private async Task<IActionResult> HandleDisallowedSignInAsync(UserManager<TUser> userManager, TUser user)
    {
        if (userManager.SupportsUserLockout && await userManager.IsLockedOutAsync(user))
        {
            IdentityApiHelper.PerformMissingAccountCheck(HttpContext, userManager, user);
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityAccountLockedOut,
                "locked_out", "account_locked_out", LogLevel.Warning, HttpContext);
            return ReturnInvalidAttempt();
        }

        if (!await userManager.CheckPasswordAsync(user, Input.Password))
        {
            if (userManager.SupportsUserPassword && !await userManager.HasPasswordAsync(user))
                IdentityApiHelper.PerformMissingAccountCheck(HttpContext, userManager, user);
            if (userManager.SupportsUserLockout && await userManager.GetLockoutEnabledAsync(user))
            {
                var failed = await userManager.AccessFailedAsync(user);
                if (failed.Succeeded && await userManager.IsLockedOutAsync(user))
                {
                    await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityAccountLockedOut,
                        "locked_out", "account_locked_out", LogLevel.Warning, HttpContext);
                    return ReturnInvalidAttempt();
                }
            }

            await signInManager.LogSignInFailureAsync(user, IdentityLoginDefaults.PrimaryFactorStage, "invalid_credentials", HttpContext);
            return ReturnInvalidAttempt();
        }

        await signInManager.LogSignInFailureAsync(user, IdentityLoginDefaults.PrimaryFactorStage, "not_allowed", HttpContext);
        return await BuildMissingConfirmationResultAsync(userManager, user);
    }

    private async Task<IActionResult> BuildMissingConfirmationResultAsync(UserManager<TUser> userManager, TUser user)
    {
        List<string> missingConfirmations = [];
        var policy = signInManager.Options.SignIn;
        if ((policy.RequireConfirmedEmail || policy.RequireConfirmedAccount) && !await userManager.IsEmailConfirmedAsync(user))
        {
            if (ConfirmationEndpoint is { } confirmationEndpoint)
            {
                var address = await userManager.GetEmailAsync(user);
                var admission = IdentityEmailDelivery.QueueRegistrationInstructions<TUser>(
                    HttpContext, address ?? string.Empty, confirmationEndpoint);
                if (admission == IdentityEmailAdmission.QueueUnavailable)
                    return this.EmailQueueUnavailable("We couldn't queue the confirmation email. Try signing in again later.");
                if (admission != IdentityEmailAdmission.Acknowledged)
                {
                    ScopeContext.Log?.AddWarning("Confirmation email skipped because the stored address is missing or invalid.");
                    ModelState.AddModelError(string.Empty, "We couldn't send a confirmation email for this account.");
                    return Page();
                }
            }
            missingConfirmations.Add("email");
        }

        if (policy.RequireConfirmedPhoneNumber && !await userManager.IsPhoneNumberConfirmedAsync(user))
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
    [StringLength(IdentityApiHelper.MaxEmailLength), IdentityEmailAddress]
    [Personal, PersonalData]
    public string Email { get; init; } = string.Empty;

    [Required]
    [DataType(DataType.Password)]
    [StringLength(IdentityPasswordRecovery.MaxNewPasswordLength)]
    [Sensitive]
    public string Password { get; init; } = string.Empty;

    [Display(Name = "Remember me?")]
    public bool RememberMe { get; init; }
}
