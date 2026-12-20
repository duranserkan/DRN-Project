using System.Globalization;
using DRN.Framework.Utils.Logging;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal sealed class RegistrationEmailWorker(RegistrationEmailQueue queue, IServiceScopeFactory scopes,
    ILogger<RegistrationEmailWorker> logger, IHttpContextAccessor accessor, IOptions<IdentityConfirmationOptions> options) : BackgroundService
{
    private const string TimeoutWarning = "Queued email delivery timed out.";
    private const string DeliveryFailureWarning = "The queued email could not be processed.";
    private Task _timeoutWarning = Task.CompletedTask;

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        queue.Requests.RunAsync(DeliverAsync, options.Value.ResendDeliveryTimeout, ReportTimeoutAsync, stoppingToken);

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        queue.Requests.Complete();
        try
        {
            if (ExecuteTask != null) await ExecuteTask.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The host drain period ended. Cancel remaining work.
        }
        finally
        {
            await base.StopAsync(cancellationToken);
        }
    }

    private Task ReportTimeoutAsync(RegistrationEmailRequest request, TimeoutException deadline)
    {
        var active = queue.TimedOut(request);
        // Timeout diagnostics must outlive delivery cancellation without blocking the queue.
        if (_timeoutWarning.IsCompleted)
        {
            var diagnostics = active.Diagnostics;
            var waiting = active.RecoverySkipped ? active.InitialPasswordRequest?.Diagnostics : null;
            _timeoutWarning = Task.Run(async () =>
            {
                await LogWarningAsync(diagnostics, TimeoutWarning, deadline);
                if (waiting is { } skipped)
                    await LogWarningAsync(skipped, "Password setup delivery could not start before the recovery deadline.");
            }, CancellationToken.None);
        }
        return Task.CompletedTask;
    }

    private async Task LogWarningAsync(RegistrationEmailDiagnostics diagnostics, string warning, Exception? exception = null)
    {
        try
        {
            if (!logger.IsEnabled(LogLevel.Warning)) return;
            // Delivery still owns its scope if it outlives the deadline.
            await using var scope = scopes.CreateAsyncScope();
            if (scope.ServiceProvider.GetService<IScopedLog>() is { } log)
            {
                diagnostics.AddTo(log);
                log.AddWarning(warning, exception);
                logger.LogScoped(log);
                return;
            }
        }
        catch (Exception)
        {
            // A host's scoped diagnostics may require a request. Use the worker logger below.
        }

        LogFallbackWarning(diagnostics, warning, exception);
    }

    private void LogFallbackWarning(RegistrationEmailDiagnostics diagnostics, string warning, Exception? exception = null)
    {
        try
        {
            if (diagnostics == default)
                logger.LogWarning(exception, "{DeliveryWarning}", warning);
            else
                logger.LogWarning(exception, "{DeliveryWarning} OriginCorrelationId={OriginCorrelationId} ChangeUserId={ChangeUserId}",
                    warning, diagnostics.OriginCorrelationId, diagnostics.ChangeUserId);
        }
        catch (Exception)
        {
            // Keep processing the queue even when the fallback provider fails.
        }
    }

    private async Task DeliverAsync(RegistrationEmailRequest request, CancellationToken cancellationToken)
    {
        queue.BeginDelivery(request, cancellationToken);
        await TryDeliverAsync(request, cancellationToken);
        if (request.RecoverySkipped && queue.FinishSkippedRecovery(request) is { } initialPassword)
            await TryDeliverAsync(initialPassword, cancellationToken);
    }

    private async Task TryDeliverAsync(RegistrationEmailRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await DeliverInScopeAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Host stores, diagnostic providers, and async disposers can include private data in exceptions.
            await LogWarningAsync(request.Diagnostics, DeliveryFailureWarning);
        }
    }

    private async Task DeliverInScopeAsync(RegistrationEmailRequest request, CancellationToken cancellationToken)
    {
        var http = new DefaultHttpContext
        {
            RequestAborted = cancellationToken,
            Request =
            {
                Scheme = request.Scheme,
                Host = request.Key.Host,
                PathBase = request.PathBase,
                Path = request.Path,
                RouteValues = request.RouteValues
            }
        };
        http.SetEndpoint(request.Endpoint);
        http.Features.Set<IRequestCultureFeature>(new RequestCultureFeature(request.Culture, null));
        CultureInfo.CurrentCulture = request.Culture.Culture;
        CultureInfo.CurrentUICulture = request.Culture.UICulture;
        accessor.HttpContext = http;
        var processed = false;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            http.RequestServices = scope.ServiceProvider;
            await DeliverAndLogAsync(request, http);
            processed = true;
        }
        catch (Exception) when (processed)
        {
            // Disposal must not turn a completed send into a retry or suppress a skipped lookup's follow-up.
            LogFallbackWarning(request.Diagnostics, "Queued email scope cleanup failed after processing.");
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    private async Task DeliverAndLogAsync(RegistrationEmailRequest request, HttpContext http)
    {
        IScopedLog? log = null;
        try
        {
            log = http.RequestServices.GetService<IScopedLog>();
            if (log != null)
            {
                http.Features.Set(log);
                request.Diagnostics.AddTo(log);
            }
        }
        catch (Exception) { LogFallbackWarning(request.Diagnostics, "Queued email diagnostics unavailable."); }
        IdentityEmailDeliveryWarning? warning;
        try
        {
            warning = await request.DeliverAsync(http);
        }
        catch (SmtpDeliveryException ex)
        {
            warning = ex.GetDeliveryWarning(log);
        }
        var message = warning?.GetMessage(request.DeliveryKey.IsRecovery);
        try
        {
            if (message != null)
            {
                if (log == null) LogFallbackWarning(request.Diagnostics, message);
                else log.AddWarning(message);
            }
            if (log?.HasWarning == true) logger.LogScoped(log);
        }
        catch (Exception)
        {
            LogFallbackWarning(request.Diagnostics, message ?? "Queued email diagnostics unavailable.");
        }
    }
}
