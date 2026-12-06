using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Requests a new confirmation link for an unconfirmed registration.</summary>
public delegate Task ResendRegistrationEmail(HttpContext context, string email);

/// <summary>Acknowledged includes duplicate and rate-limited requests to keep account eligibility private.</summary>
public enum IdentityEmailAdmission { Acknowledged, InvalidEmail, QueueUnavailable }

public static class IdentityEmailDelivery
{
    /// <summary>Queues account instructions under the shared resend limits. A reset code requires a confirmed account at delivery.</summary>
    public static bool TryQueueRegistrationInstructions<TUser>(HttpContext context, string email, ApiEndpoint confirmationEndpoint, bool passwordReset = false)
        where TUser : class => QueueRegistrationInstructions<TUser>(context, email, confirmationEndpoint, passwordReset) == IdentityEmailAdmission.Acknowledged;

    public static IdentityEmailAdmission QueueRegistrationInstructions<TUser>(HttpContext context, string email, ApiEndpoint confirmationEndpoint, bool passwordReset = false)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(confirmationEndpoint);
        return QueueInstructions<TUser>(context, email, confirmationEndpoint, passwordReset);
    }

    /// <summary>Queues a password reset code under the shared resend limits. Delivery requires a confirmed account.</summary>
    public static bool TryQueuePasswordResetCode<TUser>(HttpContext context, string email)
        where TUser : class => QueuePasswordResetCode<TUser>(context, email) == IdentityEmailAdmission.Acknowledged;

    public static IdentityEmailAdmission QueuePasswordResetCode<TUser>(HttpContext context, string email)
        where TUser : class => QueueInstructions<TUser>(context, email, null, true);

    private static IdentityEmailAdmission QueueInstructions<TUser>(HttpContext context, string email, ApiEndpoint? endpoint, bool passwordReset)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!IdentityApiHelper.IsValidEmail(email)) return IdentityEmailAdmission.InvalidEmail;
        return context.RequestServices.GetRequiredService<RegistrationEmailQueue>().TryEnqueue<TUser>(context, email, endpoint, passwordReset)
            ? IdentityEmailAdmission.Acknowledged : IdentityEmailAdmission.QueueUnavailable;
    }

    /// <summary>Register before AddIdentityApiEndpoints to enable the Razor resend form using the host's user type and confirmation endpoint.</summary>
    public static void RegisterFallbackWithConfirmationViews<TUser>(IServiceCollection services, ApiEndpoint confirmationEndpoint)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(confirmationEndpoint);
        RegisterFallbackWithConfirmationViews(services);
        services.TryAddSingleton<ResendRegistrationEmail>(provider =>
        {
            var queue = provider.GetRequiredService<RegistrationEmailQueue>();
            return (context, email) =>
            {
                if (!IdentityApiHelper.IsValidEmail(email))
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                else if (!queue.TryEnqueue<TUser>(context, email, confirmationEndpoint))
                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return Task.CompletedTask;
            };
        });
    }

    /// <summary>Register before AddIdentityApiEndpoints to use Razor confirmation messages and browser result pages with the fallback email transport.</summary>
    public static void RegisterFallbackWithConfirmationViews(IServiceCollection services)
    {
        RegisterFallback(services);
        services.AddOptions<IdentityConfirmationOptions>()
            .Validate(options => !string.IsNullOrWhiteSpace(options.Subject) && !options.Subject.Any(char.IsControl),
                "The confirmation subject must be nonempty and on one line.")
            .Validate(options => IsLocalDestination(options.SignInUrl) && IsLocalDestination(options.ResendUrl) &&
                                 IsLocalDestination(options.SuccessRedirectUrl), "Confirmation destinations must be local application URLs.")
            .ValidateOnStart();
        services.TryAddTransient<IdentityConfirmationViews>();
        services.TryAddTransient(typeof(IEmailSender<>), typeof(IdentityMessageSender<>));
    }

    private static bool IsLocalDestination(string? url) => url == null || RedirectHttpResult.IsLocalUrl(url);

    /// <summary>Register before AddIdentityApiEndpoints to guard Identity's fallback transport.</summary>
    public static void RegisterFallback(IServiceCollection services)
    {
        RegisterResendQueue(services);
        services.TryAddTransient<IEmailSender>(provider =>
        {
            var smtp = provider.GetService<SmtpEmailSettings>();
            var required = RequiresDelivery(provider);
            if (smtp != null && (smtp.Enabled || (required && !string.IsNullOrWhiteSpace(smtp.Host))))
            {
                smtp.Validate(provider.GetRequiredService<IAppSettings>().IsDevelopmentEnvironment);
                return new SmtpEmailSender(smtp, provider.GetService<IHttpContextAccessor>(),
                    provider.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? default);
            }
            if (required)
                throw ExceptionFor.Configuration("Configure SMTP or register an Identity email sender before requiring email confirmation.");
            return new NoOpEmailSender();
        });
    }

    /// <summary>Register background delivery for the resend API in a host that supplies its own Identity email services.</summary>
    public static void RegisterResendQueue(IServiceCollection services)
    {
        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddOptions<IdentityConfirmationOptions>()
            .Validate(options => options.ResendDeliveryTimeout.TotalMilliseconds is >= 1 and <= uint.MaxValue - 1,
                "The resend delivery timeout must be between 1 and 4294967294 milliseconds.")
            .Validate(options => options.ResendTenantRouteParameter == null ||
                                 (options.ResendTenantRouteParameter.Length > 0 &&
                                  !options.ResendTenantRouteParameter.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))),
                "The resend tenant route parameter must be nonempty and contain no whitespace or control characters.")
            .ValidateOnStart();
        services.TryAddSingleton<RegistrationEmailQueue>();
        services.AddHostedService<RegistrationEmailWorker>();
    }

    public static async Task ValidateAsync<TUser>(IServiceProvider services) where TUser : class
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var required = RequiresDelivery(provider);
        var smtp = provider.GetService<SmtpEmailSettings>();
        if (!required && smtp?.Enabled != true)
            return;
        if (smtp == null)
            throw ExceptionFor.Configuration("Configure Smtp:FromAddress as noreply@<domain> before requiring Identity email delivery.");

        var development = provider.GetRequiredService<IAppSettings>().IsDevelopmentEnvironment;
        if (smtp.Enabled || !development)
            smtp.Validate(development);
        else
            smtp.ValidateFromAddress(development);
        provider.GetRequiredService<IEmailSender<TUser>>();
    }

    internal static async Task SendAsync(HttpContext context, Func<Task> send)
    {
        try
        {
            await send();
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested ||
            context.RequestServices?.GetService<IHostApplicationLifetime>()?.ApplicationStopping.IsCancellationRequested == true)
        {
            throw;
        }
        catch (Exception ex) when (ex is not SmtpDeliveryException)
        {
            // Custom senders can include recipients or message content in transport errors.
            throw new SmtpDeliveryException(SmtpDeliveryStage.Send);
        }
    }

    private static bool RequiresDelivery(IServiceProvider provider)
    {
        var options = provider.GetRequiredService<IOptions<IdentityOptions>>().Value.SignIn;
        return options.RequireConfirmedAccount || options.RequireConfirmedEmail;
    }
}
