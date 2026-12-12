// This file is licensed to you under the MIT license.

using System.Text;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity.Controllers;

[AttributeUsage(AttributeTargets.Method, Inherited = true)]
internal sealed class ConfirmationEmailQueryAttribute : Attribute, IAsyncAlwaysRunResultFilter, INoReferrerMetadata
{
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        IdentityConfirmationViews.SetConfirmationHeaders(context.HttpContext);
        // ApiController rejects incomplete links before the confirmation action runs.
        if (!context.ModelState.IsValid && context.Result is ObjectResult { StatusCode: StatusCodes.Status400BadRequest } &&
            IdentityConfirmationViews.ForBrowser(context.HttpContext) is { } views &&
            await views.RenderFailureResultAsync(context.HttpContext, StatusCodes.Status400BadRequest,
                context.HttpContext.Request.Query.ContainsKey("changedEmail")) is { } result)
            context.Result = result;
        await next();
    }
}

[ApiController]
[AllowAnonymous]
public abstract class IdentityRegisterControllerBase<TUser> : ControllerBase
    where TUser : class, new()
{
    private SignInManager<TUser> SignInManager => HttpContext.RequestServices.GetRequiredService<SignInManager<TUser>>();
    private IUserStore<TUser> UserStore => HttpContext.RequestServices.GetRequiredService<IUserStore<TUser>>();
    private IIdentityConfirmationService ConfirmationService => HttpContext.RequestServices.GetRequiredService<IIdentityConfirmationService>();

    [Sensitive(false, Justification = "Email confirmation endpoint descriptor.")]
    public abstract ApiEndpoint EmailEndpoint { get; }

    [HttpPost(nameof(Register))]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual async Task<IResult> Register([FromBody] RegisterRequest registration)
    {
        if (!ModelState.IsValid)
            return TypedResults.ValidationProblem(new ValidationProblemDetails(ModelState).Errors);
        var userManager = SignInManager.UserManager;
        if (!userManager.SupportsUserEmail)
            throw new NotSupportedException($"{GetType().FullName}.{nameof(Register)} requires a user store with email support.");

        var userStore = UserStore;
        var emailStore = (IUserEmailStore<TUser>)userStore;
        var email = registration.Email;

        if (!IdentityApiHelper.IsValidEmail(email))
            return IdentityApiHelper.CreateValidationProblem(IdentityResult.Failed(userManager.ErrorDescriber.InvalidEmail(email)));

        var user = new TUser();
        await userStore.SetUserNameAsync(user, email, CancellationToken.None);
        await emailStore.SetEmailAsync(user, email, CancellationToken.None);
        var result = await userManager.CreateAsync(user, registration.Password);

        if (!result.Succeeded)
            return IdentityApiHelper.CreateValidationProblem(result);

        var storedEmail = await userManager.GetEmailAsync(user);
        if (string.IsNullOrEmpty(storedEmail))
            return IdentityApiHelper.CreateValidationProblem("MissingEmail", "Users must have an email.");

        await ConfirmationService.SendConfirmationEmailAsync(user, userManager, HttpContext, EmailEndpoint, storedEmail);

        return TypedResults.Ok();
    }

    [HttpGet(nameof(ConfirmEmail))]
    [ConfirmationEmailQuery]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public virtual async Task<IResult> ConfirmEmail([FromQuery] string userId, [FromQuery] string code, [FromQuery] string? changedEmail)
    {
        IdentityConfirmationViews.SetConfirmationHeaders(HttpContext);
        var signInManager = SignInManager;
        var (confirmed, user) = await TryConfirmEmailAsync(signInManager.UserManager, userId, code, changedEmail);
        var changingEmail = confirmed ? !string.IsNullOrEmpty(changedEmail) : Request.Query.ContainsKey(nameof(changedEmail));

        if (!confirmed)
        {
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, "failed",
                changingEmail ? "email_change_failed" : "email_confirmation_failed", LogLevel.Warning, HttpContext);
        }
        else if (changingEmail)
        {
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "completed",
                "email_changed", LogLevel.Information, HttpContext);
        }

        if (IdentityConfirmationViews.ForBrowser(HttpContext) is { } views)
        {
            try
            {
                if (await views.BrowserResultAsync(HttpContext, confirmed, changingEmail) is { } browserResult)
                    return browserResult;
            }
            catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (confirmed)
            {
                signInManager.Logger.LogWarning(ex, "Confirmation result page rendering failed after email confirmation succeeded; falling back to plain text.");
            }
        }

        return confirmed ? TypedResults.Text("Thank you for confirming your email.") : TypedResults.Unauthorized();
    }

    private async Task<(bool Confirmed, TUser? User)> TryConfirmEmailAsync(UserManager<TUser> userManager, string userId, string code, string? changedEmail)
    {
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(code))
            return (false, null);

        if (await userManager.FindByIdAsync(userId) is not { } user)
            return (false, null);

        try
        {
            code = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(code));
        }
        catch (FormatException)
        {
            return (false, user);
        }

        return ((await ConfirmAccountEmailAsync(userManager, user, code, changedEmail)).Succeeded, user);
    }

    /// <summary>Applies a decoded confirmation or change token through the host's account policy.</summary>
    protected virtual async Task<IdentityResult> ConfirmAccountEmailAsync(UserManager<TUser> userManager, TUser user, string code, string? changedEmail)
    {
        if (string.IsNullOrEmpty(changedEmail))
            return await userManager.ConfirmEmailAsync(user, code);

        var result = await userManager.ChangeEmailAsync(user, changedEmail, code);
        return result.Succeeded ? await userManager.SetUserNameAsync(user, changedEmail) : result;
    }

    [HttpPost(nameof(ResendConfirmationEmail))]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual Task<IResult> ResendConfirmationEmail([FromBody] ResendConfirmationEmailRequest resendRequest)
    {
        if (!ModelState.IsValid)
            return Task.FromResult<IResult>(TypedResults.ValidationProblem(new ValidationProblemDetails(ModelState).Errors));
        var admission = IdentityEmailDelivery.QueueRegistrationInstructions<TUser>(HttpContext, resendRequest.Email, EmailEndpoint);
        return Task.FromResult(IdentityApiHelper.CreateEmailAdmissionResult(admission));
    }
}
