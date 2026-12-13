using DRN.Framework.Utils.Logging;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DRN.Framework.Hosting.Identity;

public static partial class IdentityManagerLogging
{
    /// <summary>Captures enabled Identity user, role, and sign-in manager log events into the current request's <see cref="IScopedLog"/>.</summary>
    public static IServiceCollection AddIdentityEventCapture(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpContextAccessor();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider, IdentityScopedLoggerProvider>());
        return services;
    }
}

[ProviderAlias("DrnIdentityScoped")]
public sealed class IdentityScopedLoggerProvider(IHttpContextAccessor accessor) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) =>
        ResolveEventList(categoryName) is { } eventList
            ? new CategoryScopedLogger(accessor, eventList)
            : NullLogger.Instance;

    public void Dispose() { }

    internal static string? ResolveEventList(string categoryName)
    {
        var typeName = categoryName.AsSpan();
        var genericIndex = typeName.IndexOfAny('`', '<');
        if (genericIndex >= 0) typeName = typeName[..genericIndex];
        if (typeName.EndsWith("SignInManager", StringComparison.Ordinal))
            return "IdentitySignInEvents";
        if (typeName.EndsWith("UserManager", StringComparison.Ordinal))
            return "IdentityUserEvents";
        if (typeName.EndsWith("RoleManager", StringComparison.Ordinal))
            return "IdentityRoleEvents";
        return null;
    }

    private sealed class CategoryScopedLogger(IHttpContextAccessor accessor, string eventList) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.None)
                return;

            try
            {
                if (accessor.HttpContext?.Features.Get<IScopedLog>() is { } log)
                {
                    try { log.AddToList(eventList, new IdentityEvent(eventId.Id, eventId.Name, FormatLogLevel(logLevel))); }
                    catch (Exception) { log.Add("IdentityEventCaptureUnavailable", true); }
                }
            }
            catch (Exception)
            {
                // An optional diagnostic sink must not interrupt Identity operations.
            }
        }

        private static string FormatLogLevel(LogLevel level) => level switch
        {
            LogLevel.Trace => nameof(LogLevel.Trace),
            LogLevel.Debug => nameof(LogLevel.Debug),
            LogLevel.Information => nameof(LogLevel.Information),
            LogLevel.Warning => nameof(LogLevel.Warning),
            LogLevel.Error => nameof(LogLevel.Error),
            LogLevel.Critical => nameof(LogLevel.Critical),
            LogLevel.None => nameof(LogLevel.None),
            _ => level.ToString()
        };

        private sealed record IdentityEvent(int EventId, string? EventName, string Level);
    }
}
