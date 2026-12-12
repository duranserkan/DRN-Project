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

public sealed class RegisterEmailRequest
{
    [Personal]
    public required string Email { get; init; }
}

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
    private const string FailedOutcome = "failed";

    private SignInManager<TUser> SignInManager => HttpContext.RequestServices.GetRequiredService<SignInManager<TUser>>();
    private IUserStore<TUser> UserStore => HttpContext.RequestServices.GetRequiredService<IUserStore<TUser>>();

    [Sensitive(false, Justification = "Email confirmation endpoint descriptor.")]
    public abstract ApiEndpoint EmailEndpoint { get; }

    [HttpPost(nameof(Register))]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual async Task<IResult> Register([FromBody] RegisterEmailRequest registration)
    {
        if (!ModelState.IsValid)
            return TypedResults.ValidationProblem(new ValidationProblemDetails(ModelState).Errors);
        var userManager = SignInManager.UserManager;
        if (!userManager.SupportsUserEmail)
            throw new NotSupportedException($"{GetType().FullName}.{nameof(Register)} requires a user store with email support.");

        var userStore = UserStore;
        var emailStore = (IUserEmailStore<TUser>)userStore;
        var email = registration.Email;

        if (!IdentityApiHelper.IsValidAccountEmail(email, userManager.Options))
            return IdentityApiHelper.CreateValidationProblem(IdentityResult.Failed(userManager.ErrorDescriber.InvalidEmail(email)));
        if (IdentityEmailDelivery.ReserveCallerAdmission(HttpContext) == IdentityEmailAdmission.QueueUnavailable)
            return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var user = new TUser();
        await userStore.SetUserNameAsync(user, email, HttpContext.RequestAborted);
        await emailStore.SetEmailAsync(user, email, HttpContext.RequestAborted);
        var result = await userManager.CreateAsync(user);

        if (!result.Succeeded)
        {
            var response = IdentityApiHelper.GetPublicRegistrationResult(result, userManager.ErrorDescriber, email);
            return response.Succeeded ? TypedResults.Ok() : IdentityApiHelper.CreateValidationProblem(response);
        }

        var storedEmail = await userManager.GetEmailAsync(user);
        if (string.IsNullOrEmpty(storedEmail))
            return IdentityApiHelper.CreateValidationProblem("MissingEmail", "Users must have an email.");

        await QueueRegistrationAsync(userManager, user, storedEmail);

        return TypedResults.Ok();
    }

    private async Task QueueRegistrationAsync(UserManager<TUser> users, TUser user, string email)
    {
        try
        {
            if (IdentityEmailDelivery.QueueRegistrationInstructions<TUser>(HttpContext, email, EmailEndpoint) == IdentityEmailAdmission.Acknowledged)
                return;
        }
        catch (Exception) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            // Creation has committed. A caller can retry through ResendConfirmationEmail.
        }
        await users.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, FailedOutcome,
            "registration_dispatch_failed", LogLevel.Warning, HttpContext);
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
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery, FailedOutcome,
                changingEmail ? "email_change_failed" : "email_confirmation_failed", LogLevel.Warning, HttpContext);
        }
        else if (changingEmail)
        {
            await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "completed",
                "email_changed", LogLevel.Information, HttpContext);
        }
        else
        {
            await SendInitialPasswordCodeAsync(signInManager, user!);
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
            catch (Exception) when (confirmed)
            {
                AuthAuditLogging.LogEvent(signInManager.Logger, subjectId: null, HostingLogEvents.IdentityRecovery,
                    FailedOutcome, "confirmation_view_failed", LogLevel.Warning, HttpContext);
            }
        }

        return confirmed ? TypedResults.Text("Thank you for confirming your email.") : TypedResults.Unauthorized();
    }

    private async Task SendInitialPasswordCodeAsync(SignInManager<TUser> signInManager, TUser user)
    {
        // Confirmation has committed. A delivery failure can be retried through Forgot.
        try
        {
            var sender = HttpContext.RequestServices.GetRequiredService<IEmailSender<TUser>>();
            await IdentityPasswordRecovery.SendCodeAsync(HttpContext, signInManager.UserManager, sender, user);
        }
        catch (Exception)
        {
            AuthAuditLogging.LogEvent(signInManager.Logger, subjectId: null, HostingLogEvents.IdentityRecovery,
                FailedOutcome, "password_reset_dispatch_failed", LogLevel.Warning, HttpContext);
        }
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

        var changingEmail = !string.IsNullOrEmpty(changedEmail);
        var alreadyConfirmed = await userManager.IsEmailConfirmedAsync(user);
        if (changingEmail != alreadyConfirmed)
            return (false, user);

        return ((await ConfirmAccountEmailAsync(userManager, user, code, changedEmail)).Succeeded, user);
    }

    /// <summary>Applies a decoded confirmation or change token through the host's account policy.</summary>
    protected virtual async Task<IdentityResult> ConfirmAccountEmailAsync(UserManager<TUser> userManager, TUser user, string code, string? changedEmail)
    {
        if (string.IsNullOrEmpty(changedEmail))
        {
            // Never activate a password chosen before mailbox ownership was established.
            if (await userManager.HasPasswordAsync(user))
                return IdentityResult.Failed(userManager.ErrorDescriber.InvalidToken());
            return await userManager.ConfirmEmailAsync(user, code);
        }

        if (!IdentityApiHelper.IsValidAccountEmail(changedEmail, userManager.Options) ||
            UserStore is not IStagedIdentityStore<TUser> store)
            return IdentityResult.Failed(userManager.ErrorDescriber.InvalidToken());

        // ChangeEmailAsync verifies the token, validates both identifiers and persists one update.
        var committed = false;
        try
        {
            await store.SetUserNameAsync(user, changedEmail, HttpContext.RequestAborted);
            HttpContext.RequestAborted.ThrowIfCancellationRequested();
            var result = await userManager.ChangeEmailAsync(user, changedEmail, code);
            committed = result.Succeeded;
            return result;
        }
        finally
        {
            if (!committed) store.DiscardChanges(user);
        }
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
