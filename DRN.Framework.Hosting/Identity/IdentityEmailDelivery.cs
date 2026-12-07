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
public delegate Task<IdentityEmailAdmission> ResendRegistrationEmail(HttpContext context, string email);

/// <summary>Acknowledged includes duplicate and rate-limited requests to keep account eligibility private.</summary>
public enum IdentityEmailAdmission { Acknowledged, InvalidEmail, QueueUnavailable }

internal readonly record struct IdentityEmailDeliveryWarning(SmtpDeliveryStage? FailedStage)
{
    internal static IdentityEmailDeliveryWarning MissingStoredEmail => new(null);

    internal string GetMessage(bool isRecovery)
    {
        if (FailedStage is { } stage)
            return isRecovery ? $"Password reset email delivery failed during {stage}."
                : $"Confirmation email resend failed during {stage}.";

        return isRecovery ? "Password reset email skipped because the account has no stored email address."
            : "Confirmation email resend skipped because the account has no stored email address.";
    }
}

public static class IdentityEmailDelivery
{
    /// <summary>Charge this submission before account checks. The next queued message on this request uses that admission.</summary>
    public static IdentityEmailAdmission ReserveCallerAdmission(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.RequestServices.GetRequiredService<RegistrationEmailQueue>().ReserveCaller(context);
    }

    /// <summary>Queues a confirmation link under the shared resend limits.</summary>
    public static IdentityEmailAdmission QueueRegistrationInstructions<TUser>(HttpContext context, string email, ApiEndpoint confirmationEndpoint)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(confirmationEndpoint);
        return QueueInstructions<TUser>(context, email, confirmationEndpoint);
    }

    /// <summary>Queues a password reset code under the shared resend limits. Delivery requires a confirmed account.</summary>
    public static IdentityEmailAdmission QueuePasswordResetCode<TUser>(HttpContext context, string email)
        where TUser : class => QueueInstructions<TUser>(context, email, null);

    private static IdentityEmailAdmission QueueInstructions<TUser>(HttpContext context, string email, ApiEndpoint? endpoint,
        RegistrationEmailQueue? queue = null)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!IdentityApiHelper.IsValidEmail(email)) return IdentityEmailAdmission.InvalidEmail;
        queue ??= context.RequestServices.GetRequiredService<RegistrationEmailQueue>();
        return queue.TryEnqueue<TUser>(context, email, endpoint)
            ? IdentityEmailAdmission.Acknowledged : IdentityEmailAdmission.QueueUnavailable;
    }

    /// <summary>Register before AddIdentityApiEndpoints to enable the Razor resend form using the host's user type and confirmation endpoint.</summary>
    public static void RegisterFallbackWithConfirmationViews<TUser>(IServiceCollection services, ApiEndpoint confirmationEndpoint)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(confirmationEndpoint);
        RegisterFallbackWithConfirmationViews(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IdentityEmailStartupCheck, IdentityEmailStartupCheck<TUser>>());
        services.AddHostedService<IdentityEmailStartupValidation>();
        services.TryAddSingleton<ResendRegistrationEmail>(provider =>
        {
            var queue = provider.GetRequiredService<RegistrationEmailQueue>();
            return (context, email) => Task.FromResult(QueueInstructions<TUser>(context, email, confirmationEndpoint, queue));
        });
    }

    /// <summary>Register before AddIdentityApiEndpoints to use Razor confirmation messages and browser result pages with the fallback email transport.</summary>
    public static void RegisterFallbackWithConfirmationViews(IServiceCollection services)
    {
        RegisterFallback(services);
        services.AddOptions<IdentityConfirmationOptions>()
            .Validate(options => !string.IsNullOrWhiteSpace(options.Subject) && !options.Subject.Any(char.IsControl),
                "The confirmation subject must be nonempty and on one line.")
            .Validate(options => (options.SignInUrl == null ||
                                  IdentityConfirmationTemplate.ResolveLocalSignInUrl(new DefaultHttpContext().Request, options.SignInUrl) != null) &&
                                 IsLocalDestination(options.ResendUrl) &&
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
                smtp.Validate(IsDevelopment(provider));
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

        var development = IsDevelopment(provider);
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

    private static bool IsDevelopment(IServiceProvider provider) => provider.GetService<IAppSettings>()?.IsDevelopmentEnvironment ??
        provider.GetService<IHostEnvironment>()?.IsDevelopment() == true;

    private static bool RequiresDelivery(IServiceProvider provider)
    {
        var options = provider.GetRequiredService<IOptions<IdentityOptions>>().Value.SignIn;
        return options.RequireConfirmedAccount || options.RequireConfirmedEmail;
    }
}

internal abstract class IdentityEmailStartupCheck
{
    internal abstract Task ValidateAsync();
}

internal sealed class IdentityEmailStartupCheck<TUser>(IServiceProvider services) : IdentityEmailStartupCheck where TUser : class
{
    private readonly Lazy<Task> _validation = new(() => IdentityEmailDelivery.ValidateAsync<TUser>(services));
    internal override Task ValidateAsync() => _validation.Value;
}

internal sealed class IdentityEmailStartupValidation(IEnumerable<IdentityEmailStartupCheck> checks) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => ValidateAsync(checks);
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    internal static async Task ValidateAsync(IEnumerable<IdentityEmailStartupCheck> checks)
    {
        foreach (var check in checks) await check.ValidateAsync();
    }
}
