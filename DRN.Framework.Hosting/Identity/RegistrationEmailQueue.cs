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

    internal IdentityEmailAdmission ReserveCaller(HttpContext context)
    {
        lock (_gate)
        {
            var reservation = _pending.Count >= Capacity
                ? new CallerReservation(this, IdentityEmailAdmission.QueueUnavailable, null)
                : new CallerReservation(this, IdentityEmailAdmission.Acknowledged, AdmitCaller(RateLimitPartitionKeys.GetPreAuthPartitionKey(context)));
            context.Features.Set(reservation);
            return reservation.Admission;
        }
    }

    private sealed record CallerReservation(RegistrationEmailQueue Queue, IdentityEmailAdmission Admission, string? Suppression);

    private CallerReservation? TakeReservation(HttpContext context)
    {
        var reservation = context.Features.Get<CallerReservation>();
        if (reservation?.Queue != this) return null;
        context.Features.Set<CallerReservation>(null);
        return reservation;
    }

    private string? CheckCallerAdmission(string caller)
    {
        if (_clock.GetElapsedTime(_windowStart) >= TimeSpan.FromMinutes(1))
        {
            _callerAdmissions.Clear();
            _windowStart = _clock.GetTimestamp();
        }
        var known = _callerAdmissions.TryGetValue(caller, out var count);
        if (count >= CallerLimit) return "CallerLimit";
        if (!known && _callerAdmissions.Count >= MaxCallersPerWindow) return "CallerWindowFull";
        return null;
    }

    private void RecordCallerAdmission(string caller) =>
        _callerAdmissions[caller] = _callerAdmissions.GetValueOrDefault(caller) + 1;

    private string? AdmitCaller(string caller)
    {
        var suppression = CheckCallerAdmission(caller);
        if (suppression == null) RecordCallerAdmission(caller);
        return suppression;
    }

    internal bool TryEnqueue<TUser>(HttpContext context, string email, ApiEndpoint? endpoint,
        string? changeUserId = null, string? stamp = null) where TUser : class
    {
        var origin = context.Request;
        var key = CreateKey(typeof(TUser), context, email, endpoint == null, changeUserId, stamp);
        string? suppression;
        lock (_gate)
        {
            var reservation = TakeReservation(context);
            if (_pending.Count >= Capacity || reservation?.Admission == IdentityEmailAdmission.QueueUnavailable) return false;
            if (_pending.Contains(key)) return true;
            suppression = ResolveSuppression(context, key.Tenant, reservation, out var caller);
            if (suppression == null)
            {
                if (!Requests.TryEnqueue((origin, email, endpoint, key),
                        static args => new Request<TUser>(args.origin, args.email, args.endpoint, args.key)))
                    return false;
                if (caller != null) RecordCallerAdmission(caller);
                _pending.Add(key);
                return true;
            }
        }
        try { context.Features.Get<IScopedLog>()?.Add("IdentityMailSuppressionReason", suppression); }
        catch (Exception) { /* Diagnostics must preserve the public acknowledgement. */ }
        return true;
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

    private string? ResolveSuppression(HttpContext context, string? tenant, CallerReservation? reservation, out string? caller)
    {
        caller = null;
        if (_tenantRouteParameter != null && string.IsNullOrWhiteSpace(tenant)) return "MissingTenant";
        if (reservation != null) return reservation.Suppression;
        caller = RateLimitPartitionKeys.GetPreAuthPartitionKey(context);
        return CheckCallerAdmission(caller);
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

    private sealed class Request<TUser>(HttpRequest origin, string email, ApiEndpoint? endpoint, RegistrationEmailKey key)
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
                return await IdentityPasswordRecovery.DeliverCodeAsync(context, users, sender, Email);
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

    private Task ReportTimeoutAsync(RegistrationEmailRequest _, TimeoutException deadline)
    {
        // The single consumer keeps draining even if a log provider blocks synchronously.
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
