using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Concurrency;
using DRN.Framework.Utils.Logging;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal abstract class RegistrationEmailRequest(HttpRequest origin, string email)
{
    [Personal] internal string Email { get; } = email;
    internal string Scheme { get; } = origin.Scheme;
    internal HostString Host { get; } = origin.Host;
    internal PathString PathBase { get; } = origin.PathBase;
    internal RouteValueDictionary RouteValues { get; } = [with(origin.RouteValues)];

    internal abstract Task<string?> DeliverAsync(HttpContext context);
}

internal sealed class RegistrationEmailQueue
{
    internal const int MaxEmailLength = 254;
    internal BoundedWorkQueue<RegistrationEmailRequest> Requests { get; } = new(128);

    internal Task EnqueueAsync<TUser>(HttpContext context, string email, ApiEndpoint endpoint) where TUser : class
    {
        // Delivery can outlive the submitting request. Copy its processed origin and route values while the request is active.
        if (!Requests.TryEnqueue((context.Request, email, endpoint), static args => new Request<TUser>(args.Request, args.email, args.endpoint)))
            throw new BadHttpRequestException("Confirmation email requests are busy. Try again later.", StatusCodes.Status503ServiceUnavailable);
        return Task.CompletedTask;
    }

    private sealed class Request<TUser>(HttpRequest origin, string email, ApiEndpoint endpoint) : RegistrationEmailRequest(origin, email)
        where TUser : class
    {
        internal override async Task<string?> DeliverAsync(HttpContext context)
        {
            var services = context.RequestServices;
            var users = services.GetRequiredService<UserManager<TUser>>();
            var user = await users.FindByEmailAsync(Email);
            if (user == null || await users.IsEmailConfirmedAsync(user)) return null;

            var storedEmail = await users.GetEmailAsync(user);
            if (string.IsNullOrEmpty(storedEmail))
                return "Confirmation email resend skipped because the account has no stored email address.";

            context.RequestAborted.ThrowIfCancellationRequested();
            var confirmation = services.GetRequiredService<IIdentityConfirmationService>();
            await confirmation.SendConfirmationEmailAsync(user, users, context, endpoint, storedEmail);
            return null;
        }
    }
}

internal sealed class RegistrationEmailWorker(RegistrationEmailQueue queue, IServiceScopeFactory scopes,
    ILogger<RegistrationEmailWorker> logger, IHttpContextAccessor accessor, IOptions<IdentityConfirmationOptions> options) : BackgroundService
{
    private const string TimeoutWarning = "Queued confirmation email delivery timed out.";
    private const string DeliveryFailureWarning = "The queued confirmation email could not be processed.";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var timeout = options.Value.ResendDeliveryTimeout;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await queue.Requests.RunAsync(DeliverAsync, timeout,
                    (_, deadline) => LogWarningAsync(TimeoutWarning, deadline), stoppingToken);
                return;
            }
            catch (TimeoutException) when (!stoppingToken.IsCancellationRequested)
            {
                // A host service's own timeout can contain private details. Resume with the next item.
                await LogWarningAsync(TimeoutWarning);
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                // Scope creation, disposal, or host services can fail outside DeliverAsync. Resume with the next item.
                await LogWarningAsync(DeliveryFailureWarning);
            }
        }
    }

    private async Task LogWarningAsync(string warning, Exception? exception = null)
    {
        try
        {
            if (!logger.IsEnabled(LogLevel.Warning)) return;
            // Delivery still owns its scope if it outlives the deadline.
            await using var scope = scopes.CreateAsyncScope();
            if (scope.ServiceProvider.GetService<IScopedLog>() is { } log)
            {
                log.AddWarning(warning, exception);
                logger.LogScoped(log);
                return;
            }
        }
        catch (Exception)
        {
            // A host's scoped diagnostics may require a request. Use the worker logger below.
        }

        LogFallbackWarning(warning, exception);
    }

    private void LogFallbackWarning(string warning, Exception? exception = null)
    {
        try { logger.LogWarning(exception, "{DeliveryWarning}", warning); }
        catch (Exception)
        {
            // Keep processing the queue even when the fallback provider fails.
        }
    }

    private async Task DeliverAsync(RegistrationEmailRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        IScopedLog? log = null;
        string? warning;
        try
        {
            // Link generation and Razor rendering need the original routing data with the worker's services and cancellation token.
            var http = new DefaultHttpContext
            {
                RequestServices = services, RequestAborted = cancellationToken,
                Request =
                {
                    Scheme = request.Scheme,
                    Host = request.Host,
                    PathBase = request.PathBase,
                    RouteValues = request.RouteValues
                }
            };
            accessor.HttpContext = http;
            log = services.GetService<IScopedLog>();
            warning = await request.DeliverAsync(http);
        }
        catch (SmtpDeliveryException ex)
        {
            warning = $"Confirmation email resend failed during {ex.Stage}.";
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Store and transport exception messages can contain addresses or confirmation links.
            warning = DeliveryFailureWarning;
        }
        finally
        {
            accessor.HttpContext = null;
        }

        if (warning != null)
        {
            if (log == null)
                LogFallbackWarning(warning);
            else
                log.AddWarning(warning);
        }
        if (log?.HasWarning == true)
            logger.LogScoped(log);
    }
}
