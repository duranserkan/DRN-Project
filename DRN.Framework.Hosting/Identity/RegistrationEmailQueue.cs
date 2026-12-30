using System.Globalization;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Concurrency;
using DRN.Framework.Utils.Logging;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

// Traversing Type exposes assembly paths and can exhaust the capture budget before the account ID.
internal sealed record RegistrationEmailKey([property: IgnoreLog] Type UserType, HostString Host, string? PathBase, string? Tenant,
    [property: Personal] string? NormalizedEmail, bool IsRecovery, [property: IgnoreLog] string? StoreUserId = null)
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
    internal RegistrationEmailKey DeliveryKey { get; set; } = key;
    internal bool IncludeAccountSetup { get; set; }
    internal RegistrationEmailDiagnostics Diagnostics { get; init; }
    internal string Scheme { get; } = origin.Scheme;
    internal PathString Path { get; } = origin.Path;
    internal PathString PathBase { get; } = origin.PathBase;
    internal Endpoint? Endpoint { get; } = origin.HttpContext.GetEndpoint();
    internal RouteValueDictionary RouteValues { get; } = [with(origin.RouteValues)];
    internal RequestCulture Culture { get; } = new(CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
    internal RegistrationEmailRequest? InitialPasswordRequest { get; set; }
    internal CancellationToken DeliveryCancellation { get; set; }
    internal bool DeliveringInitialPassword { get; set; }
    internal bool RecoverySkipped { get; private protected set; } = key.IsRecovery;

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
    private readonly Dictionary<RegistrationEmailKey, RegistrationEmailRequest> _pending = [];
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
        if (!Requests.CanEnqueue) return new(this, IdentityEmailAdmission.QueueUnavailable, context: context);
        if (_tenantRouteParameter != null && string.IsNullOrWhiteSpace(GetTenant(context.Request)))
            return new(this, IdentityEmailAdmission.Acknowledged, "MissingTenant", context: context);

        var reason = CheckCallerAdmission(context, out var partition);
        if (reason != null) return new(this, IdentityEmailAdmission.Acknowledged, reason, context: context);

        BoundedWorkQueue<RegistrationEmailRequest>.Reservation? slot = null;
        if (holdSlot)
        {
            slot = Requests.TryReserve();
            if (slot == null) return new(this, IdentityEmailAdmission.QueueUnavailable, context: context);
        }

        RecordCallerAdmission(partition);
        return new(this, IdentityEmailAdmission.Acknowledged, slot: slot, context: context);
    }

    private IdentityMailReservation? TakeReservation(HttpContext context)
    {
        var reservation = context.Features.Get<IdentityMailReservation>();
        if (reservation?.Queue != this) return null;
        context.Features.Set<IdentityMailReservation>(null);
        return reservation.IsDisposed ? null : reservation;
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

    internal static async Task NotifyFactorChangeAsync<TUser>(HttpContext context, UserManager<TUser> users, TUser user, string subject,
        string? recoveryUserId = null) where TUser : class
    {
        try
        {
            // Administrator-assisted recovery always notifies the verified account.
            if (recoveryUserId == null && context.RequestServices.GetService<IOptions<DrnIdentityOptions>>()?.Value.NotifyFactorChanges != true)
                return;
            if (!users.SupportsUserEmail || !await users.IsEmailConfirmedAsync(user)) return;
            NotifyFactorChange<TUser>(context, recoveryUserId ?? await users.GetUserIdAsync(user), await users.GetEmailAsync(user), subject);
        }
        catch (Exception)
        {
            // A notice failure cannot undo a committed change. Store errors can contain private data.
            LogAdmission(context, "FactorNoticeLookupFailed", failed: true);
        }
    }

    internal static void NotifyFactorChange<TUser>(HttpContext context, string userId, string? confirmedEmail, string subject)
        where TUser : class
    {
        try
        {
            if (string.IsNullOrWhiteSpace(userId) || !IdentityApiHelper.IsValidEmail(confirmedEmail) || subject.Any(char.IsControl))
            {
                LogAdmission(context, "InvalidFactorNotice", failed: true);
                return;
            }
            var queue = context.RequestServices.GetRequiredService<RegistrationEmailQueue>();
            var origin = context.Request;
            var tenant = queue._tenantRouteParameter == null ? null : queue.GetTenant(origin);
            if (queue.IsMissingTenant(tenant))
            {
                LogAdmission(context, "MissingTenant");
                return;
            }
            // Each committed change needs its own notice, independent of public resend limits.
            var input = new FactorNoticeInput(origin, confirmedEmail, userId, subject, tenant);
            if (!queue.Requests.TryEnqueue(input, static data => data.Create<TUser>()))
                LogAdmission(context, "FactorNoticeQueueUnavailable", failed: true);
        }
        catch (Exception)
        {
            LogAdmission(context, "FactorNoticeQueueFailed", failed: true);
        }
    }

    internal bool TryQueueInitialPasswordCode<TUser>(HttpContext context, string email) where TUser : class
    {
        var key = CreateKey(typeof(TUser), context, email, true, null, null);
        return TryEnqueue<TUser>(context, email, null, key, out _, initialPassword: true, includeAccountSetup: false);
    }

    internal bool TryEnqueue<TUser>(HttpContext context, string email, ApiEndpoint? endpoint) where TUser : class =>
        TryEnqueue<TUser>(context, email, endpoint, null, null, out _);

    internal bool TryEnqueue<TUser>(HttpContext context, string email, ApiEndpoint? endpoint,
        string? changeUserId, string? stamp, out bool suppressed, bool includeAccountSetup = false) where TUser : class
    {
        var key = CreateKey(typeof(TUser), context, email, endpoint == null, changeUserId, stamp);
        return TryEnqueue<TUser>(context, email, endpoint, key, out suppressed, initialPassword: false, includeAccountSetup);
    }

    private bool TryEnqueue<TUser>(HttpContext context, string email, ApiEndpoint? endpoint, RegistrationEmailKey key,
        out bool suppressed, bool initialPassword, bool includeAccountSetup) where TUser : class
    {
        suppressed = false;
        var origin = context.Request;
        var diagnostics = new RegistrationEmailDiagnostics(GetOriginCorrelationId(context), key.ChangeUserId);
        string? suppression;
        lock (_gate)
        {
            using var reservation = TakeReservation(context);
            if (reservation?.Admission == IdentityEmailAdmission.QueueUnavailable || Requests.IsClosed) return false;
            var pending = initialPassword || includeAccountSetup ? GetActiveRequest(key) : _pending.GetValueOrDefault(key);
            if (initialPassword && pending != null)
            {
                pending.InitialPasswordRequest ??= new Request<TUser>(this, origin, email, endpoint, key) { Diagnostics = diagnostics };
                return true;
            }
            if (reservation?.Slot == null && Requests.AvailableSlots == 0) return false;
            if (pending != null)
            {
                // A confirmation-only API request can be waiting for the same mailbox as a setup resend.
                if (includeAccountSetup) pending.IncludeAccountSetup = true;
                return true;
            }
            suppression = ResolveSuppression(context, key.Tenant, reservation, initialPassword, out var caller);
            if (suppression == null && IsCoolingDown(key))
                suppression = "RecipientCooldown";
            if (suppression == null)
            {
                var request = new Request<TUser>(this, origin, email, endpoint, key)
                {
                    Diagnostics = diagnostics,
                    IncludeAccountSetup = includeAccountSetup
                };
                return TryQueueRequest(request, reservation, caller);
            }
        }
        suppressed = true;
        LogAdmission(context, suppression);
        return true;
    }

    private bool TryQueueRequest(RegistrationEmailRequest request, IdentityMailReservation? reservation, string? caller)
    {
        var queued = reservation?.Slot?.TryEnqueue(request) ?? Requests.TryEnqueue(request);
        if (!queued) return false;
        if (caller != null) RecordCallerAdmission(caller);
        // A canceled delivery retains its own slot until it exits. Release checks ownership by reference.
        _pending[request.Key] = request;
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

    private bool IsCoolingDown(RegistrationEmailKey key) =>
        _recent.TryGetValue(key, out var sent) && _clock.GetElapsedTime(sent) < RecipientCooldown;

    private RegistrationEmailRequest? GetActiveRequest(RegistrationEmailKey key) =>
        _pending.TryGetValue(key, out var request) && !request.DeliveryCancellation.IsCancellationRequested ? request : null;

    private bool ContinueSetupOrRelease(RegistrationEmailRequest request)
    {
        lock (_gate)
        {
            if (request.IncludeAccountSetup) return true;
            // A later setup request must get its own slot once this lookup has decided to skip it.
            RemovePending(request);
            return false;
        }
    }

    private bool TryClaimRecovery(RegistrationEmailRequest request)
    {
        lock (_gate)
        {
            if (request.DeliveryCancellation.IsCancellationRequested) return false;
            var recovery = request.Key with { IsRecovery = true };
            if (IsCoolingDown(recovery) || GetActiveRequest(recovery) != null) return false;

            // Keep both keys on the admitted slot through dispatch, even during graceful shutdown.
            request.DeliveryKey = recovery;
            _pending[recovery] = request;
            return true;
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
        if (IsMissingTenant(tenant)) return "MissingTenant";
        if (reservation != null) return reservation.Suppression;
        // Registration already charged the caller. Only a verified first confirmation triggers this follow-up.
        if (initialPassword) return null;
        return CheckCallerAdmission(context, out caller);
    }

    private bool IsMissingTenant(string? tenant) => _tenantRouteParameter != null && string.IsNullOrWhiteSpace(tenant);

    private string? GetTenant(HttpRequest request) => _tenantRouteParameter == null
        ? GetRoutePartition(request.RouteValues)
        : Convert.ToString(request.RouteValues[_tenantRouteParameter], CultureInfo.InvariantCulture);

    private static string? GetRoutePartition(RouteValueDictionary values)
    {
        // The API and Razor form have different MVC selectors. Other route parameters may select a store.
        var parameters = values.Where(pair => !MvcRouteSelectors.Contains(pair.Key))
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => KeyValuePair.Create(pair.Key.ToUpperInvariant(), Convert.ToString(pair.Value, CultureInfo.InvariantCulture)));
        return QueryString.Create(parameters).Value ?? string.Empty;
    }

    internal void BeginDelivery(RegistrationEmailRequest request, CancellationToken cancellationToken)
    {
        lock (_gate) request.DeliveryCancellation = cancellationToken;
    }

    internal RegistrationEmailRequest TimedOut(RegistrationEmailRequest request)
    {
        lock (_gate)
        {
            // The deadline can elapse before the handler has entered BeginDelivery.
            request.DeliveryCancellation = new CancellationToken(canceled: true);
            return request.DeliveringInitialPassword ? request.InitialPasswordRequest! : request;
        }
    }

    internal RegistrationEmailRequest? FinishSkippedRecovery(RegistrationEmailRequest request)
    {
        lock (_gate)
        {
            // Confirmation can commit after the first lookup. Either recheck in this slot or let a later confirmation enqueue.
            if (request.DeliveryCancellation.IsCancellationRequested) return null;
            if (request.InitialPasswordRequest != null)
            {
                request.DeliveringInitialPassword = true;
                return request.InitialPasswordRequest;
            }
            RemovePending(request);
            return null;
        }
    }

    private void Release(RegistrationEmailRequest request)
    {
        if (request is FactorNotice) return;
        lock (_gate) RemovePending(request);
    }

    private void RemovePending(RegistrationEmailRequest request)
    {
        if (ReferenceEquals(_pending.GetValueOrDefault(request.Key), request))
            _pending.Remove(request.Key);
        if (!ReferenceEquals(request.Key, request.DeliveryKey) && ReferenceEquals(_pending.GetValueOrDefault(request.DeliveryKey), request))
            _pending.Remove(request.DeliveryKey);
    }

    private readonly record struct FactorNoticeInput(HttpRequest Origin, [property: Personal] string Email, string UserId,
        string Subject, string? Tenant)
    {
        internal FactorNotice Create<TUser>() where TUser : class
        {
            // Notices never coalesce. Skip the route partition and mailbox normalization.
            var key = new RegistrationEmailKey(typeof(TUser), Origin.Host, Origin.PathBase.Value, Tenant, null, false, UserId);
            return new FactorNotice(Origin, Email, key, Subject)
            {
                Diagnostics = new(GetOriginCorrelationId(Origin.HttpContext), key.ChangeUserId)
            };
        }
    }

    private sealed class FactorNotice(HttpRequest origin, string email, RegistrationEmailKey key, string subject)
        : RegistrationEmailRequest(origin, email, key)
    {
        internal override async Task<IdentityEmailDeliveryWarning?> DeliverAsync(HttpContext context)
        {
            const string body = "The two-factor settings for your account changed. If you did not make this change, contact support immediately.";
            var transport = context.RequestServices.GetRequiredService<IEmailSender>();
            context.RequestAborted.ThrowIfCancellationRequested();
            if (transport is NoOpEmailSender)
                return new IdentityEmailDeliveryWarning(SmtpDeliveryStage.Send, IsFactorNotice: true);
            try
            {
                await IdentityEmailDelivery.SendAsync(context, () => transport.SendIdentityMessageAsync(Email, subject, body, body));
                return null;
            }
            catch (SmtpDeliveryException ex)
            {
                return ex.GetDeliveryWarning(context.Features.Get<IScopedLog>()) with { IsFactorNotice = true };
            }
        }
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
                return await DeliverRecoveryAsync(context, users);
            if (Key.StoreUserId is { } id)
                return await DeliverChangeAsync(context, users, id);
            var user = await users.FindByEmailAsync(Email);
            if (user == null) return null;
            if (await users.IsEmailConfirmedAsync(user))
            {
                if (!owner.ContinueSetupOrRelease(this) || !users.SupportsUserPassword || await users.HasPasswordAsync(user))
                    return null;
                context.RequestAborted.ThrowIfCancellationRequested();
                if (!owner.TryClaimRecovery(this)) return null;
                return await DeliverRecoveryAsync(context, users, user);
            }

            var storedEmail = await users.GetEmailAsync(user);
            if (string.IsNullOrEmpty(storedEmail))
                return IdentityEmailDeliveryWarning.MissingStoredEmail;

            context.RequestAborted.ThrowIfCancellationRequested();
            var confirmation = services.GetRequiredService<IIdentityConfirmationService>();
            await confirmation.SendConfirmationEmailAsync(user, users, context, endpoint!, storedEmail);
            owner.MarkDelivered(Key);
            return null;
        }

        private async Task<IdentityEmailDeliveryWarning?> DeliverRecoveryAsync(HttpContext context, UserManager<TUser> users, TUser? user = null)
        {
            RecoverySkipped = true;
            var sender = context.RequestServices.GetRequiredService<IEmailSender<TUser>>();
            var result = user == null
                ? await IdentityPasswordRecovery.DeliverCodeAsync(context, users, sender, Email, OnDispatch)
                : await IdentityPasswordRecovery.DeliverCodeForUserAsync(context, users, sender, user, OnDispatch);
            RecoverySkipped = !result.Delivered && result.Warning == null;
            if (result.Delivered) owner.MarkDelivered(DeliveryKey);
            return result.Warning;

            void OnDispatch() => RecoverySkipped = false;
        }

        private async Task<IdentityEmailDeliveryWarning?> DeliverChangeAsync(HttpContext context, UserManager<TUser> users, string id)
        {
            var user = await users.FindByIdAsync(id);
            if (user == null || !await users.IsEmailConfirmedAsync(user) ||
                (users.SupportsUserSecurityStamp && await users.GetSecurityStampAsync(user) != Key.SecurityStamp) ||
                await users.FindByEmailAsync(Email) != null || await users.FindByNameAsync(Email) != null)
                return null;

            context.RequestAborted.ThrowIfCancellationRequested();
            var confirmation = context.RequestServices.GetRequiredService<IIdentityConfirmationService>();
            await confirmation.SendConfirmationEmailAsync(user, users, context, endpoint!, Email, isChange: true);
            owner.MarkDelivered(Key);
            var current = await users.GetEmailAsync(user);
            if (string.IsNullOrEmpty(current) || context.RequestServices.GetService<IEmailSender<TUser>>() is not IdentityMessageSender<TUser> notifications)
                return null;

            context.RequestAborted.ThrowIfCancellationRequested();
            try
            {
                await IdentityEmailDelivery.SendAsync(context, () => notifications.NotifyChangeAsync(current));
                return null;
            }
            catch (SmtpDeliveryException ex)
            {
                return ex.GetDeliveryWarning(context.Features.Get<IScopedLog>()) with { IsChangeNotice = true };
            }
        }
    }
}
