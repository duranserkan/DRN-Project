// This file is licensed to you under the MIT license.

using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity.Controllers;

public sealed class RegisterEmailRequest
{
    [Personal]
    public required string Email { get; init; }
}

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, Inherited = true)]
internal sealed class ConfirmationEmailQueryAttribute : Attribute, IAsyncAlwaysRunResultFilter, INoReferrerMetadata
{
    public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        var http = context.HttpContext;
        IdentityConfirmationViews.SetConfirmationHeaders(http);
        if (context.Result is BadRequestResult or ObjectResult { StatusCode: StatusCodes.Status400BadRequest } &&
            IdentityConfirmationViews.ForBrowser(http) is { } views)
        {
            var changingEmail = HttpMethods.IsPost(http.Request.Method)
                ? http.Features.Get<IFormFeature>()?.Form?.ContainsKey("changedEmail") == true
                : http.Request.Query.ContainsKey("changedEmail");
            try
            {
                context.Result = await views.RenderResultAsync(http, StatusCodes.Status400BadRequest, changingEmail) ?? context.Result;
            }
            catch (Exception) when (!http.RequestAborted.IsCancellationRequested)
            {
                // Keep the original bad request if the optional result page fails.
            }
        }
        await next();
    }
}

[ApiController]
[IdentityRequest]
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
            return IdentityApiHelper.CreateValidationProblem(ModelState);
        var userManager = SignInManager.UserManager;
        if (!userManager.SupportsUserEmail)
            ScopeContext.Problem.Configuration($"{GetType().FullName}.{nameof(Register)} requires a user store with email support.");

        var userStore = UserStore;
        var emailStore = (IUserEmailStore<TUser>)userStore;
        var email = registration.Email;

        if (!IdentityApiHelper.IsValidAccountEmail(email, userManager.Options))
            return IdentityApiHelper.CreateValidationProblem(IdentityResult.Failed(userManager.ErrorDescriber.InvalidEmail(email)));
        using var reservation = IdentityEmailDelivery.ReserveRegistration(HttpContext);
        if (reservation.Admission == IdentityEmailAdmission.QueueUnavailable)
            return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (reservation.Suppressed) return TypedResults.Ok();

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
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public virtual Task<IResult> ConfirmEmail([FromQuery] string userId, [FromQuery] string code, [FromQuery] string? changedEmail)
    {
        var action = Url.Action(nameof(ApplyConfirmation));
        if (action == null || !Url.IsLocalUrl(action))
            return Task.FromResult<IResult>(TypedResults.BadRequest());
        return Task.FromResult(IdentityConfirmationViews.ConfirmationForm(HttpContext, action, userId, code, changedEmail));
    }

    [HttpPost(nameof(ConfirmEmail))]
    [ConfirmationEmailQuery]
    [EmailLinkAntiforgery]
    [Consumes("application/x-www-form-urlencoded")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public virtual async Task<IResult> ApplyConfirmation([FromForm] string userId, [FromForm] string code, [FromForm] string? changedEmail)
    {
        var signInManager = SignInManager;
        var outcome = await IdentityEmailConfirmation.ApplyAsync(HttpContext, signInManager, userId, code, changedEmail,
            ModelState.ContainsKey(nameof(changedEmail)), ConfirmAccountEmailAsync);

        if (IdentityConfirmationViews.ForBrowser(HttpContext) is { } views)
        {
            try
            {
                if (await views.BrowserResultAsync(HttpContext, outcome.Confirmed, outcome.IsAddressChange) is { } browserResult)
                    return browserResult;
            }
            catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception) when (outcome.Confirmed)
            {
                await signInManager.LogIdentityEventAsync(outcome.User, HostingLogEvents.IdentityRecovery,
                    FailedOutcome, "confirmation_view_failed", LogLevel.Warning, HttpContext);
            }
        }

        return outcome.Confirmed ? TypedResults.Text("Thank you for confirming your email.") : TypedResults.Unauthorized();
    }

    /// <summary>Applies a decoded confirmation or change token through the host's account policy.</summary>
    protected virtual Task<IdentityResult> ConfirmAccountEmailAsync(UserManager<TUser> userManager, TUser user, string code, string? changedEmail) =>
        IdentityEmailConfirmation.ConfirmAccountEmailAsync(HttpContext, userManager, user, code, changedEmail);

    [HttpPost(nameof(ResendConfirmationEmail))]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual Task<IResult> ResendConfirmationEmail([FromBody] ResendConfirmationEmailRequest resendRequest)
    {
        if (!ModelState.IsValid)
            return Task.FromResult<IResult>(IdentityApiHelper.CreateValidationProblem(ModelState));
        var admission = IdentityEmailDelivery.QueueRegistrationInstructions<TUser>(HttpContext, resendRequest.Email, EmailEndpoint);
        return Task.FromResult(IdentityApiHelper.CreateEmailAdmissionResult(admission));
    }
}
