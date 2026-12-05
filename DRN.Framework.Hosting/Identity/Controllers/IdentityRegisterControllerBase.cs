// This file is licensed to you under the MIT license.

using System.Text;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.WebUtilities;

namespace DRN.Framework.Hosting.Identity.Controllers;

[AttributeUsage(AttributeTargets.Method, Inherited = true)]
internal sealed class ConfirmationEmailQueryAttribute : Attribute, IAsyncAlwaysRunResultFilter
{
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        // ApiController rejects incomplete links before the confirmation action runs.
        if (!context.ModelState.IsValid && context.Result is ObjectResult { StatusCode: StatusCodes.Status400BadRequest } &&
            IdentityConfirmationViews.ForBrowser(context.HttpContext) is { } views)
            context.Result = await views.RenderAsync(context.HttpContext, StatusCodes.Status400BadRequest,
                context.HttpContext.Request.Query.ContainsKey("changedEmail"));
        await next();
    }
}

[ApiController]
[AllowAnonymous]
public abstract class IdentityRegisterControllerBase<TUser> : ControllerBase
    where TUser : IdentityUser, new()
{
    private readonly SignInManager<TUser> _signInManager;
    private readonly IUserStore<TUser> _userStore;
    private readonly IIdentityConfirmationService _confirmationService;

    protected IdentityRegisterControllerBase()
    {
        var sp = ScopeContext.Services;
        _signInManager = sp.GetRequiredService<SignInManager<TUser>>();
        _userStore = sp.GetRequiredService<IUserStore<TUser>>();
        _confirmationService = sp.GetRequiredService<IIdentityConfirmationService>();
    }

    [Sensitive(false, Justification = "Email confirmation endpoint descriptor.")]
    public abstract ApiEndpoint EmailEndpoint { get; }

    [HttpPost(nameof(Register))]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual async Task<IResult> Register([FromBody] RegisterRequest registration)
    {
        var userManager = _signInManager.UserManager;
        if (!userManager.SupportsUserEmail)
            throw new NotSupportedException($"{GetType().FullName}.{nameof(Register)} requires a user store with email support.");

        var emailStore = (IUserEmailStore<TUser>)_userStore;
        var email = registration.Email;

        if (string.IsNullOrEmpty(email) || !IdentityApiHelper.EmailAddressAttribute.IsValid(email))
            return IdentityApiHelper.CreateValidationProblem(IdentityResult.Failed(userManager.ErrorDescriber.InvalidEmail(email)));

        var user = new TUser();
        await _userStore.SetUserNameAsync(user, email, CancellationToken.None);
        await emailStore.SetEmailAsync(user, email, CancellationToken.None);
        var result = await userManager.CreateAsync(user, registration.Password);

        if (!result.Succeeded)
            return IdentityApiHelper.CreateValidationProblem(result);

        var storedEmail = await userManager.GetEmailAsync(user);
        if (string.IsNullOrEmpty(storedEmail))
            return IdentityApiHelper.CreateValidationProblem("MissingEmail", "Users must have an email.");

        await _confirmationService.SendConfirmationEmailAsync(user, userManager, HttpContext, EmailEndpoint, storedEmail);

        return TypedResults.Ok();
    }

    [HttpGet(nameof(ConfirmEmail))]
    [ConfirmationEmailQuery]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public virtual async Task<IResult> ConfirmEmail([FromQuery] string userId, [FromQuery] string code, [FromQuery] string? changedEmail)
    {
        var confirmed = await TryConfirmEmailAsync(userId, code, changedEmail);
        if (IdentityConfirmationViews.ForBrowser(HttpContext) is { } views)
        {
            var status = confirmed ? StatusCodes.Status200OK : StatusCodes.Status401Unauthorized;
            var page = await views.RenderAsync(HttpContext, status, !string.IsNullOrEmpty(changedEmail));
            return Results.Content(page.Content, page.ContentType, statusCode: status);
        }

        return confirmed ? TypedResults.Text("Thank you for confirming your email.") : TypedResults.Unauthorized();
    }

    private async Task<bool> TryConfirmEmailAsync(string userId, string code, string? changedEmail)
    {
        var userManager = _signInManager.UserManager;
        if (await userManager.FindByIdAsync(userId) is not { } user)
            return false;

        try
        {
            code = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(code));
        }
        catch (FormatException)
        {
            return false;
        }

        IdentityResult result;

        if (string.IsNullOrEmpty(changedEmail))
            result = await userManager.ConfirmEmailAsync(user, code);
        else
        {
            // As with Identity UI, email and username are one and the same. So when we update the email,
            // we need to update the username.
            result = await userManager.ChangeEmailAsync(user, changedEmail, code);
            if (result.Succeeded)
                result = await userManager.SetUserNameAsync(user, changedEmail);
        }

        return result.Succeeded;
    }

    [HttpPost(nameof(ResendConfirmationEmail))]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual async Task<IResult> ResendConfirmationEmail([FromBody] ResendConfirmationEmailRequest resendRequest)
    {
        var userManager = _signInManager.UserManager;
        if (await userManager.FindByEmailAsync(resendRequest.Email) is not { } user)
            return TypedResults.Ok();

        var storedEmail = await userManager.GetEmailAsync(user);
        if (string.IsNullOrEmpty(storedEmail))
        {
            ScopeContext.Log.AddWarning("Confirmation email resend skipped because the account has no stored email address.");
            return TypedResults.Ok();
        }

        try
        {
            await _confirmationService.SendConfirmationEmailAsync(user, userManager, HttpContext, EmailEndpoint, storedEmail);
        }
        catch (SmtpDeliveryException ex)
        {
            ScopeContext.Log.AddWarning($"Confirmation email resend failed during {ex.Stage}.");
        }

        return TypedResults.Ok();
    }
}
