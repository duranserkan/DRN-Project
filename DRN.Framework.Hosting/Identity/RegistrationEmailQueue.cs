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

// Traversing Type exposes assembly paths and can exhaust the capture budget before the account ID.
internal sealed record RegistrationEmailKey([property: IgnoreLog] Type UserType, HostString Host, string? PathBase, string? Tenant,
    [property: Personal] string NormalizedEmail, bool IsRecovery, [property: IgnoreLog] string? StoreUserId = null)
{
    // Custom stores can use an email address as the lookup key.
    public string? ChangeUserId => string.IsNullOrWhiteSpace(StoreUserId) || StoreUserId.Contains('@') ? null : StoreUserId;

    // Include the stamp in record equality without printing it in the generated ToString.
    [Sensitive] internal string? SecurityStamp { get; init; }
}

internal abstract class RegistrationEmailRequest(HttpRequest origin, string email, RegistrationEmailKey key)
{
    [Personal] internal string Email { get; } = email;
    internal RegistrationEmailKey Key { get; } = key;
    internal RegistrationEmailDiagnostics Diagnostics { get; init; }
    internal string Scheme { get; } = origin.Scheme;
    internal PathString Path { get; } = origin.Path;
    internal PathString PathBase { get; } = origin.PathBase;
    internal Endpoint? Endpoint { get; } = origin.HttpContext.GetEndpoint();
    internal RouteValueDictionary RouteValues { get; } = [with(origin.RouteValues)];
    internal RequestCulture Culture { get; } = new(CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);

    internal abstract Task<IdentityEmailDeliveryWarning?> DeliverAsync(HttpContext context);
}

internal readonly record struct RegistrationEmailDiagnostics(string? OriginCorrelationId, string? ChangeUserId)
{
    internal void AddTo(IScopedLog log)
    {
        try
        {
            if (OriginCorrelationId != null) log.Add(nameof(OriginCorrelationId), OriginCorrelationId);
            if (ChangeUserId != null) log.Add(nameof(ChangeUserId), ChangeUserId);
        }
        catch (Exception) { /* A diagnostic provider must not prevent delivery. */ }
    }
}

internal sealed class RegistrationEmailQueue
{
    private const int Capacity = 128;
    private const int CallerLimit = 5;
    private const int MaxCallersPerWindow = 1024;
    private static readonly UpperInvariantLookupNormalizer DefaultNormalizer = new();
    private static readonly TimeSpan RecipientCooldown = TimeSpan.FromMinutes(1);
    private static readonly HashSet<string> MvcRouteSelectors = [with(StringComparer.OrdinalIgnoreCase), "controller", "action", "area", "page", "handler"];
    private readonly TimeProvider _clock;
    private readonly string? _tenantRouteParameter;
    private readonly bool _ignorePathBaseCase;
    private readonly Lock _gate = new();
    private readonly HashSet<RegistrationEmailKey> _pending = [];
    private readonly Dictionary<string, int> _callerAdmissions = [];
    private readonly Dictionary<RegistrationEmailKey, long> _recent = [];
    private readonly Queue<RegistrationEmailKey> _deliveryOrder = new();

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
            reservation = ReserveSubmission(context, holdSlot);
            context.Features.Set(reservation);
        }
        if (holdSlot && reservation.Suppression != null) LogAdmission(context, reservation.Suppression);
        return reservation;
    }

    private IdentityMailReservation ReserveSubmission(HttpContext context, bool holdSlot)
    {
        if (!Requests.CanEnqueue) return new(this, IdentityEmailAdmission.QueueUnavailable);
        var reason = CheckCallerAdmission(context, out var partition);
        if (reason == null) RecordCallerAdmission(partition);
        if (_tenantRouteParameter != null && string.IsNullOrWhiteSpace(GetTenant(context.Request))) reason = "MissingTenant";
        if (!holdSlot || reason != null) return new(this, IdentityEmailAdmission.Acknowledged, reason);

        return Requests.TryReserve() is { } slot
            ? new(this, IdentityEmailAdmission.Acknowledged, slot: slot)
            : new(this, IdentityEmailAdmission.QueueUnavailable);
    }

    private IdentityMailReservation? TakeReservation(HttpContext context)
    {
        var reservation = context.Features.Get<IdentityMailReservation>();
        if (reservation?.Queue != this) return null;
        context.Features.Set<IdentityMailReservation>(null);
        return reservation;
    }

    private string? CheckCallerAdmission(HttpContext context, out string partition)
    {
        if (_clock.GetElapsedTime(_windowStart) >= TimeSpan.FromMinutes(1))
        {
            _callerAdmissions.Clear();
            _windowStart = _clock.GetTimestamp();
        }
        // Keep every active IP counter. Additional IPs share one bounded allowance until the window resets.
        var caller = RateLimitPartitionKeys.GetPreAuthPartitionKey(context);
        partition = _callerAdmissions.Count >= MaxCallersPerWindow && !_callerAdmissions.ContainsKey(caller)
            ? "overflow" : caller;
        return _callerAdmissions.GetValueOrDefault(partition) >= CallerLimit ? "CallerLimit" : null;
    }

    private void RecordCallerAdmission(string caller) =>
        _callerAdmissions[caller] = _callerAdmissions.GetValueOrDefault(caller) + 1;

    internal bool TryEnqueue<TUser>(HttpContext context, string email, ApiEndpoint? endpoint) where TUser : class =>
        TryEnqueue<TUser>(context, email, endpoint, null, null, out _);

    internal bool TryQueueInitialPasswordCode<TUser>(HttpContext context, string email) where TUser : class =>
        TryEnqueue<TUser>(context, email, null, null, null, out _, initialPassword: true);

    internal bool TryEnqueue<TUser>(HttpContext context, string email, ApiEndpoint? endpoint,
        string? changeUserId, string? stamp, out bool suppressed, bool initialPassword = false) where TUser : class
    {
        suppressed = false;
        var origin = context.Request;
        var key = CreateKey(typeof(TUser), context, email, endpoint == null, changeUserId, stamp);
        var diagnostics = new RegistrationEmailDiagnostics(GetOriginCorrelationId(context), key.ChangeUserId);
        string? suppression;
        lock (_gate)
        {
            using var reservation = TakeReservation(context);
            if (reservation?.Admission == IdentityEmailAdmission.QueueUnavailable ||
                (reservation?.Slot == null && !Requests.CanEnqueue)) return false;
            if (_pending.Contains(key)) return true;
            suppression = ResolveSuppression(context, key.Tenant, reservation, initialPassword, out var caller);
            if (suppression == null && _recent.TryGetValue(key, out var sent) && _clock.GetElapsedTime(sent) < RecipientCooldown)
                suppression = "RecipientCooldown";
            if (suppression == null)
            {
                var request = new Request<TUser>(this, origin, email, endpoint, key)
                {
                    Diagnostics = diagnostics
                };
                var queued = reservation?.Slot?.TryEnqueue(request) ?? Requests.TryEnqueue(request);
                if (!queued) return false;
                if (caller != null) RecordCallerAdmission(caller);
                _pending.Add(key);
                return true;
            }
        }
        suppressed = true;
        LogAdmission(context, suppression);
        return true;
    }

    private static string? GetOriginCorrelationId(HttpContext context)
    {
        try
        {
            var id = context.Features.Get<IScopedLog>()?.CorrelationId;
            return string.IsNullOrWhiteSpace(id) ? null : id;
        }
        catch (Exception) { return null; }
    }

    internal static void LogAdmission(HttpContext context, string reason, bool failed = false)
    {
        try { context.Features.Get<IScopedLog>()?.Add(failed ? "IdentityMailFailure" : "IdentityMailSuppressionReason", reason); }
        catch (Exception) { /* Diagnostics must preserve the public acknowledgement. */ }
    }

    internal void MarkDelivered(RegistrationEmailKey key)
    {
        lock (_gate)
        {
            // Admissions and pending slots bound deliveries. An IP can have several active recipient cooldowns.
            while (_deliveryOrder.TryPeek(out var oldest) && _clock.GetElapsedTime(_recent[oldest]) >= RecipientCooldown)
                _recent.Remove(_deliveryOrder.Dequeue());
            if (_recent.TryAdd(key, _clock.GetTimestamp())) _deliveryOrder.Enqueue(key);
        }
    }

    private RegistrationEmailKey CreateKey(Type userType, HttpContext context, string email, bool isRecovery, string? changeUserId, string? stamp)
    {
        var origin = context.Request;
        var tenant = GetTenant(origin);
        var normalizer = context.RequestServices?.GetService<ILookupNormalizer>() ?? DefaultNormalizer;
        var normalizedEmail = normalizer.NormalizeEmail(email) ?? email;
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
        return CheckCallerAdmission(context, out caller);
    }

    private string? GetTenant(HttpRequest request) => _tenantRouteParameter == null
        ? GetRoutePartition(request.RouteValues)
        : Convert.ToString(request.RouteValues[_tenantRouteParameter], CultureInfo.InvariantCulture);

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
            if (Key.StoreUserId is { } id)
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

    private Task ReportTimeoutAsync(RegistrationEmailRequest request, TimeoutException deadline)
    {
        // Keep draining even if a log provider blocks synchronously.
        if (_timeoutWarning.IsCompleted)
        {
            var diagnostics = request.Diagnostics;
            _timeoutWarning = Task.Run(() => LogWarningAsync(diagnostics, TimeoutWarning, deadline));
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
        if (log != null)
        {
            http.Features.Set(log);
            request.Diagnostics.AddTo(log);
        }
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
            if (log == null) LogFallbackWarning(request.Diagnostics, message);
            else log.AddWarning(message);
        }
        if (log?.HasWarning == true) logger.LogScoped(log);
    }
}
