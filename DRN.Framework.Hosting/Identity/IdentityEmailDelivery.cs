using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Extensions;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Acknowledged includes duplicate and rate-limited requests to keep account eligibility private.</summary>
public enum IdentityEmailAdmission { Acknowledged, InvalidEmail, QueueUnavailable }

/// <summary>Holds a queue slot until the message is enqueued or account creation finishes without delivery.</summary>
public sealed class IdentityMailReservation : IDisposable
{
    private Action? _release;

    internal IdentityMailReservation(RegistrationEmailQueue queue, IdentityEmailAdmission admission, string? suppression, Action? release)
    {
        Queue = queue;
        Admission = admission;
        Suppression = suppression;
        _release = release;
    }

    internal RegistrationEmailQueue Queue { get; }
    internal string? Suppression { get; }
    public IdentityEmailAdmission Admission { get; }
    public bool Suppressed => Suppression != null;
    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}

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
    /// <summary>Use before creating an account. A suppressed request receives the normal acknowledgement without any writes.</summary>
    public static IdentityMailReservation ReserveRegistration(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.RequestServices.GetRequiredService<RegistrationEmailQueue>().ReserveRegistration(context);
    }

    /// <summary>Charge this submission before account checks. The next queued message on this request uses that admission.</summary>
    public static IdentityEmailAdmission ReserveCallerAdmission(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.RequestServices.GetRequiredService<RegistrationEmailQueue>().ReserveCaller(context);
    }

    /// <summary>Queues a confirmation link under the shared resend limits.</summary>
    public static IdentityEmailAdmission QueueRegistrationInstructions<TUser>(HttpContext context, string email, ApiEndpoint confirmationEndpoint)
        where TUser : class => QueueRegistrationInstructions<TUser>(context, email, confirmationEndpoint, out _);

    public static IdentityEmailAdmission QueueRegistrationInstructions<TUser>(HttpContext context, string email, ApiEndpoint confirmationEndpoint,
        out bool suppressed)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(confirmationEndpoint);
        return QueueInstructions<TUser>(context, email, confirmationEndpoint, out suppressed);
    }

    /// <summary>Queues a password reset code under the shared resend limits. Delivery requires a confirmed account.</summary>
    public static IdentityEmailAdmission QueuePasswordResetCode<TUser>(HttpContext context, string email)
        where TUser : class => QueuePasswordResetCode<TUser>(context, email, out _);

    public static IdentityEmailAdmission QueuePasswordResetCode<TUser>(HttpContext context, string email, out bool suppressed)
        where TUser : class => QueueInstructions<TUser>(context, email, null, out suppressed);

    private static IdentityEmailAdmission QueueInstructions<TUser>(HttpContext context, string email, ApiEndpoint? endpoint, out bool suppressed)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(context);
        suppressed = false;
        if (!IdentityApiHelper.IsValidEmail(email)) return IdentityEmailAdmission.InvalidEmail;
        var queue = context.RequestServices.GetRequiredService<RegistrationEmailQueue>();
        return queue.TryEnqueue<TUser>(context, email, endpoint, null, null, out suppressed)
            ? IdentityEmailAdmission.Acknowledged : IdentityEmailAdmission.QueueUnavailable;
    }

    /// <summary>Register before AddIdentityApiEndpoints to validate email delivery at startup and provide fallback email delivery.</summary>
    public static void RegisterFallback<TUser>(IServiceCollection services)
        where TUser : class
    {
        RegisterFallback(services);
        services.TryAddSingleton<IdentityEmailStartupCheck<TUser>>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIdentityEmailStartupCheck, IdentityEmailStartupCheckForwarder<TUser>>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDrnStartupCheck, IdentityEmailStartupCheckForwarder<TUser>>());
    }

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
                return new SmtpEmailSender(smtp, provider.GetRequiredService<IHttpContextAccessor>(),
                    provider.GetRequiredService<IOptions<IdentityConfirmationOptions>>().Value.ResendDeliveryTimeout);
            }
            if (required)
                throw ExceptionFor.Configuration("Configure SMTP or register an Identity email sender before requiring email confirmation.");
            return new NoOpEmailSender();
        });
        services.TryAddTransient(typeof(IEmailSender<>), typeof(IdentityMessageSender<>));
    }

    /// <summary>Register background delivery for confirmation resends and password recovery in a host that supplies its own Identity email services.</summary>
    public static void RegisterResendQueue(IServiceCollection services)
    {
        if (services.Any(descriptor => descriptor.ImplementationType == typeof(ConfigureConfirmationFromIdentityOptions)))
            return;

        services.AddLogging();
        services.AddRouting();
        services.AddHttpContextAccessor();
        services.TryAddScoped<IIdentityConfirmationService, IdentityConfirmationService>();
        services.Insert(0, ServiceDescriptor.Singleton<IConfigureOptions<IdentityConfirmationOptions>, ConfigureConfirmationFromIdentityOptions>());
        services.AddOptions<IdentityConfirmationOptions>()
            .Validate(options => options.ResendDeliveryTimeout.TotalMilliseconds is >= 1 and <= uint.MaxValue - 1,
                "The resend delivery timeout must be between 1 and 4294967294 milliseconds.")
            .Validate(options => options.ResendTenantRouteParameter == null ||
                                 (options.ResendTenantRouteParameter.Length > 0 &&
                                  !options.ResendTenantRouteParameter.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))),
                "The resend tenant route parameter must be nonempty and contain no whitespace or control characters.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Subject) && !options.Subject.Any(char.IsControl),
                "The confirmation subject must be nonempty and on one line.")
            .ValidateOnStart();
        services.AddOptions<DrnPageOptions>()
            .Validate(options => DrnPageOptions.IsValidPageName(options.Confirmation.ResultPage),
                "Confirmation.ResultPage must be a Razor page name such as /User/ConfirmationResult, without .cshtml, or null.")
            .Validate(options => IsLocalDestination(options.Confirmation.SuccessRedirectUrl),
                "Confirmation.SuccessRedirectUrl must be a local application URL, or null.")
            .Validate(options => IsLocalDestination(options.Confirmation.FailureRedirectUrl),
                "Confirmation.FailureRedirectUrl must be a local application URL, or null.")
            .ValidateOnStart();
        services.TryAddTransient<IdentityConfirmationViews>();
        services.TryAddSingleton<RegistrationEmailQueue>();
        services.AddHostedService<RegistrationEmailWorker>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIdentityEmailStartupCheck, IdentityConfirmationStartupCheck>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDrnStartupCheck, IdentityConfirmationStartupCheck>());
        services.AddHostedService<IdentityEmailStartupValidation>();
    }

    private static bool IsLocalDestination(string? url) =>
        url == null || RedirectHttpResult.IsLocalUrl(new DefaultHttpContext().Request.ApplicationUrl(url));

    public static async Task ValidateAsync<TUser>(IServiceProvider services) where TUser : class
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var required = RequiresDelivery(provider);
        var smtp = provider.GetService<SmtpEmailSettings>();
        if (!required && smtp?.Enabled != true)
            return;

        var sender = provider.GetRequiredService<IEmailSender<TUser>>();
        var usesBuiltInSmtpFallback = sender is IdentityMessageSender<TUser> { UsesSmtpTransport: true };
        if (smtp?.Enabled == true || usesBuiltInSmtpFallback)
        {
            if (smtp == null)
                throw ExceptionFor.Configuration("Configure Smtp settings before requiring SMTP email delivery.");

            smtp.Validate(IsDevelopment(provider));
        }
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

    private sealed class ConfigureConfirmationFromIdentityOptions(IOptions<DrnIdentityOptions> identityOptions)
        : IConfigureOptions<IdentityConfirmationOptions>
    {
        public void Configure(IdentityConfirmationOptions options)
        {
            var source = identityOptions.Value.EmailConfirmation;
            options.ResendDeliveryTimeout = source.ResendDeliveryTimeout;
            options.ResendTenantRouteParameter = source.ResendTenantRouteParameter;
            options.IgnoreResendPathBaseCase = source.IgnoreResendPathBaseCase;
            options.Subject = source.Subject;
        }
    }
}

internal interface IIdentityEmailStartupCheck : IDrnStartupCheck;

internal sealed class IdentityConfirmationStartupCheck(
    IOptions<IdentityConfirmationOptions> deliveryOptions,
    IOptions<DrnPageOptions> pageOptions,
    IServiceProvider services) : IIdentityEmailStartupCheck
{
    public async Task ValidateAsync(CancellationToken cancellationToken = default)
    {
        // Temporary hosts run DRN startup checks without reaching ValidateOnStart.
        _ = deliveryOptions.Value;
        if (pageOptions.Value.Confirmation.ResultPage == null)
            return;

        await using var scope = services.CreateAsyncScope();
        try
        {
            _ = scope.ServiceProvider.GetRequiredService<IPageUtils>();
        }
        catch (Exception ex) when (ex is not ConfigurationException and not OperationCanceledException)
        {
            throw ExceptionFor.Configuration(
                "DrnPageOptions.Confirmation.ResultPage requires a resolvable IPageUtils service. Register DRN Hosting (AddDrnHosting) or a custom IPageUtils, or leave ResultPage null.",
                ex);
        }
    }
}

internal sealed class IdentityEmailStartupCheck<TUser>(IServiceProvider services) : IIdentityEmailStartupCheck where TUser : class
{
    private readonly Lazy<Task> _validation = new(() => IdentityEmailDelivery.ValidateAsync<TUser>(services));
    public Task ValidateAsync(CancellationToken cancellationToken = default) => _validation.Value;
}

internal sealed class IdentityEmailStartupCheckForwarder<TUser>(IdentityEmailStartupCheck<TUser> check) : IIdentityEmailStartupCheck
    where TUser : class
{
    public Task ValidateAsync(CancellationToken cancellationToken = default) => check.ValidateAsync(cancellationToken);
}

internal sealed class IdentityEmailStartupValidation(IEnumerable<IIdentityEmailStartupCheck> checks) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => ValidateAsync(checks, cancellationToken);
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static async Task ValidateAsync(IEnumerable<IIdentityEmailStartupCheck> checks, CancellationToken cancellationToken = default)
    {
        foreach (var check in checks)
            await check.ValidateAsync(cancellationToken);
    }
}
