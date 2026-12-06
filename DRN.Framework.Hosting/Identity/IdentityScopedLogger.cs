using System.Reflection;
using DRN.Framework.Utils.Extensions;
using DRN.Framework.Utils.Logging;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity;

public static class IdentityManagerLogging
{
    private static readonly MethodInfo RoleManagerFactoryMethod =
        typeof(IdentityManagerLogging).GetMethod(nameof(CreateRoleManager), BindingFlag.StaticNonPublic)!;

    /// <summary>Register or instrument the standard scoped user manager. Preserve host-specific registrations.</summary>
    public static IServiceCollection AddUserManagerEventCapture<TUser>(this IServiceCollection services) where TUser : class
        => AddManagerEventCapture<UserManager<TUser>>(services, CreateUserManager<TUser>);

    /// <summary>Register or instrument the standard scoped role manager. Preserve host-specific registrations.</summary>
    public static IServiceCollection AddRoleManagerEventCapture<TRole>(this IServiceCollection services) where TRole : class
        => AddManagerEventCapture<RoleManager<TRole>>(services, CreateRoleManager<TRole>);

    private static IServiceCollection AddManagerEventCapture<TManager>(IServiceCollection services, Func<IServiceProvider, TManager> create)
        where TManager : class
    {
        services.AddHttpContextAccessor();
        for (var index = services.Count - 1; index >= 0; index--)
        {
            var descriptor = services[index];
            if (descriptor.IsKeyedService || descriptor.ServiceType != typeof(TManager)) continue;
            if (IsStandardManager(descriptor))
                services[index] = ServiceDescriptor.Scoped(create);
            return services;
        }
        services.AddScoped(create);
        return services;
    }

    internal static void CaptureRegisteredRoleManagers(IServiceCollection services)
    {
        HashSet<Type>? seen = null;
        var wrapped = false;
        for (var index = services.Count - 1; index >= 0; index--)
        {
            var descriptor = services[index];
            var type = descriptor.ServiceType;
            if (descriptor.IsKeyedService || !type.IsConstructedGenericType || type.GetGenericTypeDefinition() != typeof(RoleManager<>))
                continue;
            seen ??= [];
            if (!seen.Add(type) || !IsStandardManager(descriptor)) continue;

            // Only independently registered role types need a runtime-closed factory.
            var create = RoleManagerFactoryMethod.MakeGenericMethod(type.GenericTypeArguments).CreateDelegate<Func<IServiceProvider, object>>();
            services[index] = ServiceDescriptor.Scoped(type, create);
            wrapped = true;
        }
        if (wrapped)
            services.AddHttpContextAccessor();
    }

    private static bool IsStandardManager(ServiceDescriptor descriptor) =>
        descriptor.Lifetime == ServiceLifetime.Scoped && descriptor.ImplementationType == descriptor.ServiceType;

    private static UserManager<TUser> CreateUserManager<TUser>(IServiceProvider services) where TUser : class
    {
        var accessor = services.GetRequiredService<IHttpContextAccessor>();
        var manager = StandardManager<UserManager<TUser>>.Create(services, null);
        manager.Logger = new IdentityScopedLogger<UserManager<TUser>>(manager.Logger, accessor, "IdentityUserEvents");
        return manager;
    }

    private static RoleManager<TRole> CreateRoleManager<TRole>(IServiceProvider services) where TRole : class
    {
        var accessor = services.GetRequiredService<IHttpContextAccessor>();
        var manager = StandardManager<RoleManager<TRole>>.Create(services, null);
        manager.Logger = new IdentityScopedLogger<RoleManager<TRole>>(manager.Logger, accessor, "IdentityRoleEvents");
        return manager;
    }

    private static class StandardManager<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TManager> where TManager : class
    {
        internal static readonly ObjectFactory<TManager> Create = ActivatorUtilities.CreateFactory<TManager>(Type.EmptyTypes);
    }
}

internal sealed class IdentityScopedLogger<TCategory>(ILogger inner, IHttpContextAccessor accessor, string eventList) : ILogger<TCategory>
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);
    public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        inner.Log(logLevel, eventId, state, exception, formatter);
        try
        {
            if (inner.IsEnabled(logLevel) && accessor.HttpContext?.Features.Get<IScopedLog>() is { } log)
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
