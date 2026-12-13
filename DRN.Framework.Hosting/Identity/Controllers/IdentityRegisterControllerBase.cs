// This file is licensed to you under the MIT license.

using System.Text;
using System.Text.Encodings.Web;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.SharedKernel.Attributes;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Features.Authentication;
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
internal sealed class ConfirmationEmailQueryAttribute : Attribute, IAsyncAlwaysRunResultFilter, IAsyncAuthorizationFilter, INoReferrerMetadata
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        IdentityConfirmationViews.SetConfirmationHeaders(http);
        if (HttpMethods.IsPost(http.Request.Method) && !await ValidConfirmationFormAsync(http))
            context.Result = new BadRequestResult();
    }

    private static async Task<bool> ValidConfirmationFormAsync(HttpContext http)
    {
        var antiforgery = http.RequestServices.GetRequiredService<IAntiforgery>();
        if (await antiforgery.IsRequestValidAsync(http)) return true;
        if (http.User.Identity?.IsAuthenticated != true) return false;

        // Strict cookies can be absent on the cross-site GET and present on POST.
        // Only the email token identifies the account. Preserve the original authentication result.
        var features = new FeatureCollection(http.Features);
        features.Set<IHttpAuthenticationFeature>(new HttpAuthenticationFeature());
        return await antiforgery.IsRequestValidAsync(new DefaultHttpContext(features));
    }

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
            context.Result = await views.RenderFailureResultAsync(http, StatusCodes.Status400BadRequest, changingEmail) ?? context.Result;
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
            return TypedResults.ValidationProblem(new ValidationProblemDetails(ModelState).Errors);
        var userManager = SignInManager.UserManager;
        if (!userManager.SupportsUserEmail)
            throw new NotSupportedException($"{GetType().FullName}.{nameof(Register)} requires a user store with email support.");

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
            var admission = IdentityEmailDelivery.QueueRegistrationInstructions<TUser>(HttpContext, email, EmailEndpoint, out var suppressed);
            if (admission == IdentityEmailAdmission.Acknowledged && !suppressed)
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
        IdentityConfirmationViews.SetConfirmationHeaders(HttpContext);
        var tokens = HttpContext.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(HttpContext);
        var action = Url.Action(nameof(ApplyConfirmation));
        if (action == null || !Url.IsLocalUrl(action) || tokens.RequestToken == null)
            return Task.FromResult<IResult>(TypedResults.BadRequest());
        var change = Request.Query.ContainsKey(nameof(changedEmail));
        var title = change ? "Confirm your new email address" : "Confirm your email address";
        var address = change ? Hidden(nameof(changedEmail), changedEmail ?? "") : "";
        var html = $"""
            <html lang="en"><head><meta charset="utf-8"/><meta name="viewport" content="width=device-width, initial-scale=1"/>
            <meta name="referrer" content="no-referrer"/><title>{title}</title></head>
            <body><main><h1>{title}</h1><p>Continue only if you requested this change. Otherwise, close this page.</p>
            <form method="post" action="{HtmlEncoder.Default.Encode(action)}">
            {Hidden(tokens.FormFieldName, tokens.RequestToken)}{Hidden(nameof(userId), userId)}{Hidden(nameof(code), code)}{address}
            <button type="submit">Confirm email address</button></form></main></body></html>
            """;
        return Task.FromResult<IResult>(TypedResults.Content(html, "text/html; charset=utf-8"));

        static string Hidden(string name, string value) =>
            $"<input type=\"hidden\" name=\"{HtmlEncoder.Default.Encode(name)}\" value=\"{HtmlEncoder.Default.Encode(value)}\"/>";
    }

    [HttpPost(nameof(ConfirmEmail))]
    [ConfirmationEmailQuery]
    [Consumes("application/x-www-form-urlencoded")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public virtual async Task<IResult> ApplyConfirmation([FromForm] string userId, [FromForm] string code, [FromForm] string? changedEmail)
    {
        IdentityConfirmationViews.SetConfirmationHeaders(HttpContext);
        var signInManager = SignInManager;
        var (confirmed, user) = await TryConfirmEmailAsync(signInManager.UserManager, userId, code, changedEmail);
        var changingEmail = !string.IsNullOrEmpty(changedEmail) ||
                            (!confirmed && Request.HasFormContentType && (await Request.ReadFormAsync()).ContainsKey(nameof(changedEmail)));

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
                await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery,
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
            var email = await signInManager.UserManager.GetEmailAsync(user);
            var queue = HttpContext.RequestServices.GetRequiredService<RegistrationEmailQueue>();
            if (IdentityApiHelper.IsValidEmail(email) && queue.TryQueueInitialPasswordCode<TUser>(HttpContext, email))
                return;
        }
        catch (Exception)
        {
            // Confirmation is already committed. A fresh request through Forgot can retry delivery.
        }
        await signInManager.LogIdentityEventAsync(user, HostingLogEvents.IdentityRecovery,
            FailedOutcome, "password_reset_dispatch_failed", LogLevel.Warning, HttpContext);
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
