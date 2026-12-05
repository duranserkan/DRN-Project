using System.Threading.Channels;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel.Attributes;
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
    private const int Capacity = 128;
    private int _outstanding;
    private readonly Channel<RegistrationEmailRequest> _requests = Channel.CreateBounded<RegistrationEmailRequest>(
        new BoundedChannelOptions(Capacity) { SingleReader = true });

    internal ChannelReader<RegistrationEmailRequest> Reader => _requests.Reader;

    internal Task EnqueueAsync<TUser>(HttpContext context, string email, ApiEndpoint endpoint) where TUser : class
    {
        // Capture the processed origin and routing values. Request services belong to the submitting request.
        var item = new Request<TUser>(context.Request, email, endpoint);
        if (Interlocked.Increment(ref _outstanding) > Capacity || !_requests.Writer.TryWrite(item))
        {
            ReleaseRequest();
            throw new BadHttpRequestException("Confirmation email requests are busy. Try again later.", StatusCodes.Status503ServiceUnavailable);
        }
        return Task.CompletedTask;
    }

    internal void ReleaseRequest() => Interlocked.Decrement(ref _outstanding);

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
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var timeout = options.Value.ResendDeliveryTimeout;
        await foreach (var request in queue.Reader.ReadAllAsync(stoppingToken))
        {
            if (stoppingToken.IsCancellationRequested)
            {
                queue.ReleaseRequest();
                return;
            }
            var cancellation = new CancellationTokenSource();
            // Custom stores and senders can block before returning a Task.
            var delivery = Task.Run(() => DeliverAsync(request, cancellation.Token), CancellationToken.None);
            try
            {
                await delivery.WaitAsync(timeout, stoppingToken);
            }
            catch (TimeoutException)
            {
                logger.LogWarning("Queued confirmation email delivery timed out.");
            }
            finally
            {
                _ = ReleaseWhenFinishedAsync(delivery, cancellation);
            }
        }
    }

    private async Task ReleaseWhenFinishedAsync(Task delivery, CancellationTokenSource cancellation)
    {
        using (cancellation)
        {
            // Cancellation callbacks are also sender code. Keep them off the queue and shutdown paths.
            if (!delivery.IsCompleted)
                await cancellation.CancelAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await delivery.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        queue.ReleaseRequest();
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
            var http = new DefaultHttpContext { RequestServices = services, RequestAborted = cancellationToken };
            http.Request.Scheme = request.Scheme;
            http.Request.Host = request.Host;
            http.Request.PathBase = request.PathBase;
            http.Request.RouteValues = request.RouteValues;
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
            warning = "The queued confirmation email could not be processed.";
        }
        finally
        {
            accessor.HttpContext = null;
        }

        if (warning != null)
        {
            if (log == null) logger.LogWarning("{DeliveryWarning}", warning);
            else log.AddWarning(warning);
        }
        if (log?.HasWarning == true) logger.LogScoped(log);
    }
}
