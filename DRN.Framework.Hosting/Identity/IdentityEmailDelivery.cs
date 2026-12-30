using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Extensions;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel;
using DRN.Framework.Utils.Concurrency;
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
    private HttpContext? _context;
    private int _disposed;

    internal IdentityMailReservation(RegistrationEmailQueue queue, IdentityEmailAdmission admission, string? suppression = null,
        BoundedWorkQueue<RegistrationEmailRequest>.Reservation? slot = null, HttpContext? context = null)
    {
        Queue = queue;
        Admission = admission;
        Suppression = suppression;
        Slot = slot;
        _context = context;
    }

    internal RegistrationEmailQueue Queue { get; }
    internal BoundedWorkQueue<RegistrationEmailRequest>.Reservation? Slot { get; }
    internal string? Suppression { get; }
    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    public IdentityEmailAdmission Admission { get; }
    public bool Suppressed => Suppression != null;

    public void Dispose()
    {
        Volatile.Write(ref _disposed, 1);
        Slot?.Dispose();
        var context = Interlocked.Exchange(ref _context, null);
        if (context != null && ReferenceEquals(context.Features.Get<IdentityMailReservation>(), this))
            context.Features.Set<IdentityMailReservation>(null);
    }
}

internal readonly record struct IdentityEmailDeliveryWarning(SmtpDeliveryStage? FailedStage, bool IsChangeNotice = false, bool IsFactorNotice = false)
{
    internal static IdentityEmailDeliveryWarning MissingStoredEmail => new(null);

    internal string GetMessage(bool isRecovery)
    {
        if (FailedStage is { } stage)
        {
            if (IsFactorNotice)
                return $"Two-factor security notice delivery failed during {stage}.";
            if (IsChangeNotice)
                return $"Email change security notice delivery failed during {stage}.";

            return isRecovery ? $"Password reset email delivery failed during {stage}."
                : $"Confirmation email resend failed during {stage}.";
        }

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
        where TUser : class => QueueRegistrationInstructions<TUser>(context, email, confirmationEndpoint, out suppressed, false);

    internal static IdentityEmailAdmission QueueRegistrationInstructions<TUser>(HttpContext context, string email, ApiEndpoint confirmationEndpoint,
        out bool suppressed, bool includeAccountSetup)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(confirmationEndpoint);
        return QueueInstructions<TUser>(context, email, confirmationEndpoint, out suppressed, includeAccountSetup);
    }

    /// <summary>Queues a password reset code under the shared resend limits. Delivery requires a confirmed account.</summary>
    public static IdentityEmailAdmission QueuePasswordResetCode<TUser>(HttpContext context, string email)
        where TUser : class => QueuePasswordResetCode<TUser>(context, email, out _);

    public static IdentityEmailAdmission QueuePasswordResetCode<TUser>(HttpContext context, string email, out bool suppressed)
        where TUser : class => QueueInstructions<TUser>(context, email, null, out suppressed);

    private static IdentityEmailAdmission QueueInstructions<TUser>(HttpContext context, string email, ApiEndpoint? endpoint, out bool suppressed,
        bool includeAccountSetup = false)
        where TUser : class
    {
        ArgumentNullException.ThrowIfNull(context);
        suppressed = false;
        if (!IdentityApiHelper.IsValidEmail(email)) return IdentityEmailAdmission.InvalidEmail;
        var queue = context.RequestServices.GetRequiredService<RegistrationEmailQueue>();
        return queue.TryEnqueue<TUser>(context, email, endpoint, null, null, out suppressed, includeAccountSetup: includeAccountSetup)
            ? IdentityEmailAdmission.Acknowledged : IdentityEmailAdmission.QueueUnavailable;
    }

    /// <summary>Register before AddIdentityApiEndpoints to validate email delivery at startup and provide fallback email delivery.</summary>
    public static void RegisterFallback<TUser>(IServiceCollection services)
        where TUser : class
    {
        RegisterFallback(services);
        IdentityStartupCheck.Register<IdentityEmailStartupCheck<TUser>>(services);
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
                smtp.Validate(IdentityStartupCheck.IsDevelopment(provider));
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
            .Validate(options => DrnPageOptions.IsValidPageName(options.Confirmation.FormPage),
                "Confirmation.FormPage must be a Razor page name such as /User/ConfirmEmail, without .cshtml, or null.")
            .Validate(options => DrnPageOptions.IsValidPageName(options.Confirmation.ResetPasswordPage),
                "Confirmation.ResetPasswordPage must be a Razor page name such as /User/ResetPassword, without .cshtml, or null.")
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
        IdentityStartupCheck.Register<IdentityConfirmationStartupCheck>(services);
    }

    private static bool IsLocalDestination(string? url) =>
        url == null || (ApplicationUrlExtensions.ResolveApplicationUrl(url) is { } resolved && RedirectHttpResult.IsLocalUrl(resolved));

    public static async Task ValidateAsync<TUser>(IServiceProvider services) where TUser : class
    {
        await ValidateFactorTransportAsync(services);
        await ValidateSmtpAsync<TUser>(services);
    }

    internal static async Task ValidateFactorTransportAsync(IServiceProvider services)
    {
        var identity = services.GetRequiredService<IOptions<DrnIdentityOptions>>().Value;
        if (!identity.NotifyFactorChanges && string.IsNullOrWhiteSpace(identity.AuthenticatorRecoveryRole)) return;

        await using var scope = services.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<IEmailSender>() is null or NoOpEmailSender)
            throw ExceptionFor.Configuration("Configure SMTP or register a non-generic IEmailSender for authenticator recovery and factor notices.");
    }

    internal static async Task ValidateSmtpAsync<TUser>(IServiceProvider services) where TUser : class
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var required = RequiresDelivery(provider);
        var smtp = provider.GetService<SmtpEmailSettings>();
        if (!required && smtp?.Enabled != true)
            return;

        var sender = provider.GetRequiredService<IEmailSender<TUser>>();
        // Resolving the built-in SMTP transport already validates its settings.
        if (smtp?.Enabled == true && sender is not IdentityMessageSender<TUser> { UsesSmtpTransport: true })
            smtp.Validate(IdentityStartupCheck.IsDevelopment(provider));
    }

    internal static Task SendIdentityMessageAsync(this IEmailSender transport, string email, string subject, string html, string text) =>
        transport is SmtpEmailSender smtp
            ? smtp.SendMultipartAsync(email, subject, html, text)
            : transport.SendEmailAsync(email, subject, html);

    internal static async Task SendAsync(HttpContext context, Func<Task> send)
    {
        try
        {
            await send();
        }
        catch (OperationCanceledException ex) when (context.RequestAborted.IsCancellationRequested ||
            context.RequestServices?.GetService<IHostApplicationLifetime>()?.ApplicationStopping.IsCancellationRequested == true)
        {
            // Keep cancellation semantics without exposing the sender's message or inner exception to request logs.
            throw new OperationCanceledException(ex.CancellationToken);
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

internal sealed class IdentityConfirmationStartupCheck(
    IOptions<IdentityConfirmationOptions> deliveryOptions,
    IOptions<DrnPageOptions> pageOptions,
    IServiceProvider services) : IdentityStartupCheck(() => ValidateConfirmationAsync(deliveryOptions, pageOptions, services))
{
    private static async Task ValidateConfirmationAsync(IOptions<IdentityConfirmationOptions> deliveryOptions,
        IOptions<DrnPageOptions> pageOptions, IServiceProvider services)
    {
        // Temporary hosts run DRN startup checks without reaching ValidateOnStart.
        _ = deliveryOptions.Value;
        await IdentityEmailDelivery.ValidateFactorTransportAsync(services);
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

internal sealed class IdentityEmailStartupCheck<TUser>(IServiceProvider services)
    : IdentityStartupCheck(() => IdentityEmailDelivery.ValidateSmtpAsync<TUser>(services)) where TUser : class;
