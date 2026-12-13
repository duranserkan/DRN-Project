using System.Globalization;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Concurrency;
using DRN.Framework.Utils.Logging;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal sealed record RegistrationEmailKey(Type UserType, HostString Host, string? PathBase, string? Tenant, [property: Personal] string NormalizedEmail,
    bool IsRecovery, [property: Personal] string? ChangeUserId = null)
{
    // Include the stamp in record equality without printing it in the generated ToString.
    [Sensitive] internal string? SecurityStamp { get; init; }
}

internal abstract class RegistrationEmailRequest(HttpRequest origin, string email, RegistrationEmailKey key)
{
    [Personal] internal string Email { get; } = email;
    internal RegistrationEmailKey Key { get; } = key;
    internal string Scheme { get; } = origin.Scheme;
    internal PathString Path { get; } = origin.Path;
    internal PathString PathBase { get; } = origin.PathBase;
    internal Endpoint? Endpoint { get; } = origin.HttpContext.GetEndpoint();
    internal RouteValueDictionary RouteValues { get; } = [with(origin.RouteValues)];
    internal RequestCulture Culture { get; } = new(CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);

    internal abstract Task<IdentityEmailDeliveryWarning?> DeliverAsync(HttpContext context);
}

internal sealed class RegistrationEmailQueue
{
    private const int Capacity = 128;
    private const int CallerLimit = 5;
    private const int MaxCallersPerWindow = 1024;
    private static readonly HashSet<string> MvcRouteSelectors = [with(StringComparer.OrdinalIgnoreCase), "controller", "action", "area", "page", "handler"];
    private readonly TimeProvider _clock;
    private readonly string? _tenantRouteParameter;
    private readonly bool _ignorePathBaseCase;
    private readonly Lock _gate = new();
    private readonly HashSet<RegistrationEmailKey> _pending = [];
    private readonly Dictionary<string, int> _callerAdmissions = [];
    private readonly Dictionary<RegistrationEmailKey, long> _recent = [];
    private readonly Queue<RegistrationEmailKey> _deliveryOrder = new();

    private int _reserved;
    private long _windowStart;
    internal BoundedWorkQueue<RegistrationEmailRequest> Requests { get; }

    public RegistrationEmailQueue(IOptions<IdentityConfirmationOptions>? options = null, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _windowStart = _clock.GetTimestamp();
        _tenantRouteParameter = options?.Value.ResendTenantRouteParameter;
        _ignorePathBaseCase = options?.Value.IgnoreResendPathBaseCase == true;
        Requests = new BoundedWorkQueue<RegistrationEmailRequest>(Capacity, Release);
    }

    internal IdentityEmailAdmission ReserveCaller(HttpContext context) => Reserve(context, holdSlot: false).Admission;

    internal IdentityMailReservation ReserveRegistration(HttpContext context) => Reserve(context, holdSlot: true);

    private IdentityMailReservation Reserve(HttpContext context, bool holdSlot)
    {
        IdentityMailReservation reservation;
        lock (_gate)
        {
            var full = _pending.Count + _reserved >= Capacity;
            var admission = full ? IdentityEmailAdmission.QueueUnavailable : IdentityEmailAdmission.Acknowledged;
            var reason = full ? null : ReserveSubmission(context);
            var hold = holdSlot && !full && reason == null;
            if (hold) _reserved++;
            reservation = new IdentityMailReservation(this, admission, reason, hold ? ReleaseReservation : null);
            context.Features.Set(reservation);
        }
        if (holdSlot && reservation.Suppression != null) LogSuppression(context, reservation.Suppression);
        return reservation;
    }

    private string? ReserveSubmission(HttpContext context)
    {
        var reason = AdmitCaller(RateLimitPartitionKeys.GetPreAuthPartitionKey(context));
        if (_tenantRouteParameter != null && string.IsNullOrWhiteSpace(Convert.ToString(context.Request.RouteValues[_tenantRouteParameter],
                CultureInfo.InvariantCulture))) return "MissingTenant";
        return reason;
    }

    private void ReleaseReservation()
    {
        lock (_gate) _reserved--;
    }

    private IdentityMailReservation? TakeReservation(HttpContext context)
    {
        var reservation = context.Features.Get<IdentityMailReservation>();
        if (reservation?.Queue != this) return null;
        context.Features.Set<IdentityMailReservation>(null);
        reservation.Dispose();
        return reservation;
    }

    private string? CheckCallerAdmission(string caller, out string partition)
    {
        if (_clock.GetElapsedTime(_windowStart) >= TimeSpan.FromMinutes(1))
        {
            _callerAdmissions.Clear();
            _windowStart = _clock.GetTimestamp();
        }
        // Keep every active IP counter. Additional IPs share one bounded allowance until the window resets.
        partition = _callerAdmissions.Count >= MaxCallersPerWindow && !_callerAdmissions.ContainsKey(caller)
            ? "overflow" : caller;
        return _callerAdmissions.GetValueOrDefault(partition) >= CallerLimit ? "CallerLimit" : null;
    }

    private void RecordCallerAdmission(string caller) =>
        _callerAdmissions[caller] = _callerAdmissions.GetValueOrDefault(caller) + 1;

    private string? AdmitCaller(string caller)
    {
        var suppression = CheckCallerAdmission(caller, out var partition);
        if (suppression == null) RecordCallerAdmission(partition);
        return suppression;
    }

    internal bool TryEnqueue<TUser>(HttpContext context, string email, ApiEndpoint? endpoint) where TUser : class =>
        TryEnqueue<TUser>(context, email, endpoint, null, null, out _);

    internal bool TryQueueInitialPasswordCode<TUser>(HttpContext context, string email) where TUser : class =>
        TryEnqueue<TUser>(context, email, null, null, null, out var suppressed, initialPassword: true) && !suppressed;

    internal bool TryEnqueue<TUser>(HttpContext context, string email, ApiEndpoint? endpoint,
        string? changeUserId, string? stamp, out bool suppressed, bool initialPassword = false) where TUser : class
    {
        suppressed = false;
        var origin = context.Request;
        var key = CreateKey(typeof(TUser), context, email, endpoint == null, changeUserId, stamp);
        string? suppression;
        lock (_gate)
        {
            var reservation = TakeReservation(context);
            if (_pending.Count + _reserved >= Capacity || reservation?.Admission == IdentityEmailAdmission.QueueUnavailable) return false;
            if (_pending.Contains(key)) return true;
            suppression = ResolveSuppression(context, key.Tenant, reservation, initialPassword, out var caller);
            if (suppression == null && _recent.TryGetValue(key, out var sent) && _clock.GetElapsedTime(sent) < TimeSpan.FromMinutes(1))
                suppression = "RecipientCooldown";
            if (suppression == null)
            {
                if (!Requests.TryEnqueue(new Request<TUser>(this, origin, email, endpoint, key))) return false;
                if (caller != null) RecordCallerAdmission(caller);
                _pending.Add(key);
                return true;
            }
        }
        suppressed = true;
        LogSuppression(context, suppression);
        return true;
    }

    private static void LogSuppression(HttpContext context, string reason)
    {
        try { context.Features.Get<IScopedLog>()?.Add("IdentityMailSuppressionReason", reason); }
        catch (Exception) { /* Diagnostics must preserve the public acknowledgement. */ }
    }

    internal void MarkDelivered(RegistrationEmailKey key)
    {
        lock (_gate)
        {
            // Admissions and pending slots bound deliveries. An IP can have several active recipient cooldowns.
            while (_deliveryOrder.TryPeek(out var oldest) && _clock.GetElapsedTime(_recent[oldest]) >= TimeSpan.FromMinutes(1))
                _recent.Remove(_deliveryOrder.Dequeue());
            if (_recent.TryAdd(key, _clock.GetTimestamp())) _deliveryOrder.Enqueue(key);
        }
    }

    private RegistrationEmailKey CreateKey(Type userType, HttpContext context, string email, bool isRecovery, string? changeUserId, string? stamp)
    {
        var origin = context.Request;
        var tenant = _tenantRouteParameter == null ? GetRoutePartition(origin.RouteValues) :
            Convert.ToString(origin.RouteValues[_tenantRouteParameter], CultureInfo.InvariantCulture);
        var normalizer = context.RequestServices?.GetService<ILookupNormalizer>();
        var normalizedEmail = normalizer == null ? email.Normalize().ToUpperInvariant() : normalizer.NormalizeEmail(email) ?? email;
        var prefix = origin.PathBase.Value;
        return new RegistrationEmailKey(userType, origin.Host, _ignorePathBaseCase ? prefix?.ToUpperInvariant() : prefix, tenant,
            normalizedEmail, isRecovery, changeUserId) { SecurityStamp = stamp };
    }

    private string? ResolveSuppression(HttpContext context, string? tenant, IdentityMailReservation? reservation, bool initialPassword, out string? caller)
    {
        caller = null;
        if (_tenantRouteParameter != null && string.IsNullOrWhiteSpace(tenant)) return "MissingTenant";
        if (reservation != null) return reservation.Suppression;
        // Registration already charged the caller. Only a verified first confirmation triggers this follow-up.
        if (initialPassword) return null;
        return CheckCallerAdmission(RateLimitPartitionKeys.GetPreAuthPartitionKey(context), out caller);
    }

    private static string? GetRoutePartition(RouteValueDictionary values)
    {
        // The API and Razor form have different MVC selectors. Other route parameters may select a store.
        var parameters = values.Where(pair => !MvcRouteSelectors.Contains(pair.Key))
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => KeyValuePair.Create(pair.Key.ToUpperInvariant(), Convert.ToString(pair.Value, CultureInfo.InvariantCulture)));
        return QueryString.Create(parameters).Value;
    }

    private void Release(RegistrationEmailRequest request)
    {
        lock (_gate) _pending.Remove(request.Key);
    }

    private sealed class Request<TUser>(RegistrationEmailQueue owner, HttpRequest origin, string email, ApiEndpoint? endpoint, RegistrationEmailKey key)
        : RegistrationEmailRequest(origin, email, key)
        where TUser : class
    {
        internal override async Task<IdentityEmailDeliveryWarning?> DeliverAsync(HttpContext context)
        {
            var services = context.RequestServices;
            var users = services.GetRequiredService<UserManager<TUser>>();
            if (Key.IsRecovery)
            {
                var sender = services.GetRequiredService<IEmailSender<TUser>>();
                var result = await IdentityPasswordRecovery.DeliverCodeAsync(context, users, sender, Email);
                if (result.Delivered)
                    owner.MarkDelivered(Key);
                return result.Warning;
            }
            if (Key.ChangeUserId is { } id)
            {
                await DeliverChangeAsync(context, users, id);
                return null;
            }
            var user = await users.FindByEmailAsync(Email);
            if (user == null || await users.IsEmailConfirmedAsync(user)) return null;

            var storedEmail = await users.GetEmailAsync(user);
            if (string.IsNullOrEmpty(storedEmail))
                return IdentityEmailDeliveryWarning.MissingStoredEmail;

            context.RequestAborted.ThrowIfCancellationRequested();
            var confirmation = services.GetRequiredService<IIdentityConfirmationService>();
            await confirmation.SendConfirmationEmailAsync(user, users, context, endpoint!, storedEmail);
            owner.MarkDelivered(Key);
            return null;
        }

        private async Task DeliverChangeAsync(HttpContext context, UserManager<TUser> users, string id)
        {
            var user = await users.FindByIdAsync(id);
            if (user == null || !await users.IsEmailConfirmedAsync(user) ||
                (users.SupportsUserSecurityStamp && await users.GetSecurityStampAsync(user) != Key.SecurityStamp) ||
                await users.FindByEmailAsync(Email) != null || await users.FindByNameAsync(Email) != null)
                return;

            context.RequestAborted.ThrowIfCancellationRequested();
            var confirmation = context.RequestServices.GetRequiredService<IIdentityConfirmationService>();
            await confirmation.SendConfirmationEmailAsync(user, users, context, endpoint!, Email, isChange: true);
            owner.MarkDelivered(Key);
            var current = await users.GetEmailAsync(user);
            if (!string.IsNullOrEmpty(current) && context.RequestServices.GetService<IEmailSender<TUser>>() is IdentityMessageSender<TUser> notifications)
                await notifications.NotifyChangeAsync(current);
        }
    }
}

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

    private Task ReportTimeoutAsync(RegistrationEmailRequest _, TimeoutException deadline)
    {
        // Keep draining even if a log provider blocks synchronously.
        if (_timeoutWarning.IsCompleted)
            _timeoutWarning = Task.Run(() => LogWarningAsync(TimeoutWarning, deadline));
        return Task.CompletedTask;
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
            await LogWarningAsync(DeliveryFailureWarning);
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
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            http.RequestServices = scope.ServiceProvider;
            await DeliverAndLogAsync(request, http);
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    private async Task DeliverAndLogAsync(RegistrationEmailRequest request, HttpContext http)
    {
        var log = http.RequestServices.GetService<IScopedLog>();
        if (log != null) http.Features.Set(log);
        IdentityEmailDeliveryWarning? warning;
        try
        {
            warning = await request.DeliverAsync(http);
        }
        catch (SmtpDeliveryException ex)
        {
            warning = ex.GetDeliveryWarning(log);
        }
        if (warning is { } deliveryWarning)
        {
            var message = deliveryWarning.GetMessage(request.Key.IsRecovery);
            if (log == null) LogFallbackWarning(message);
            else log.AddWarning(message);
        }
        if (log?.HasWarning == true) logger.LogScoped(log);
    }
}
