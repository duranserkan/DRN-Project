using DRN.Framework.SharedKernel.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace DRN.Framework.Utils.DependencyInjection.Attributes;

public enum RegistrationMode
{
    TryAdd=1,
    Add,
    Replace
}

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public abstract class LifetimeAttribute(ServiceLifetime serviceLifetime, Type serviceType, RegistrationMode mode, object? key)
    : Attribute
{
    public ServiceLifetime ServiceLifetime { get; } = serviceLifetime;
    public Type ServiceType { get; } = serviceType;
    public Type ImplementationType { get; internal set; } = serviceType; //will be overridden by implementation when assembly scanning performed
    public RegistrationMode Mode { get; } = mode;
    [Sensitive(false, Justification = "Dependency injection service selector.")]
    public object? Key { get; } = key;
    [Sensitive(false, Justification = "Whether the registration has a service selector.")]
    public bool HasKey => Key != null;

    public static bool HasLifetime(Type type) =>
        type is { IsAbstract: false, IsClass: true, IsVisible: true } && GetLifetimeAttributes(type, true).Any();

    public static LifetimeAttribute GetLifetime(Type type)
    {
        var attributes = GetLifetimeAttributes(type, false).ToArray();
        if (attributes.Length == 0)
            attributes = GetLifetimeAttributes(type, true).ToArray();

        var attribute = attributes.Single();
        if (attribute.ServiceLifetime != ServiceLifetime.Transient &&
            (typeof(IDomainService).IsAssignableFrom(type) || type.GetInterfaces().Any(IsSourceKnownService)))
            throw ExceptionFor.Configuration($"Service '{type.FullName}' must be registered as transient.");
        attribute.ImplementationType = type;

        return attribute;
    }

    private static IEnumerable<LifetimeAttribute> GetLifetimeAttributes(Type type, bool inherit) =>
        type.GetCustomAttributes(inherit).OfType<LifetimeAttribute>();

    private static bool IsSourceKnownService(Type contract) =>
        contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(ISourceKnownService<>);
}

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class LifetimeAttribute<TService>(ServiceLifetime serviceLifetime, RegistrationMode mode = RegistrationMode.TryAdd, object? key = null)
    : LifetimeAttribute(serviceLifetime, typeof(TService), mode, key);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class LifetimeWithKeyAttribute<TService>(ServiceLifetime serviceLifetime, object key, RegistrationMode mode = RegistrationMode.TryAdd)
    : LifetimeAttribute(serviceLifetime, typeof(TService), mode, key);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class ScopedAttribute<TService>(RegistrationMode mode = RegistrationMode.TryAdd)
    : LifetimeAttribute<TService>(ServiceLifetime.Scoped, mode);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class ScopedWithKeyAttribute<TService>(object key, RegistrationMode mode = RegistrationMode.TryAdd)
    : LifetimeWithKeyAttribute<TService>(ServiceLifetime.Scoped, key, mode);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class TransientAttribute<TService>(RegistrationMode mode = RegistrationMode.TryAdd)
    : LifetimeAttribute<TService>(ServiceLifetime.Transient, mode);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class TransientWithKeyAttribute<TService>(object key, RegistrationMode mode = RegistrationMode.TryAdd)
    : LifetimeWithKeyAttribute<TService>(ServiceLifetime.Transient, key, mode);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class SingletonAttribute<TService>(RegistrationMode mode = RegistrationMode.TryAdd)
    : LifetimeAttribute<TService>(ServiceLifetime.Singleton, mode);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class SingletonWithKeyAttribute<TService>(object key, RegistrationMode mode = RegistrationMode.TryAdd)
    : LifetimeWithKeyAttribute<TService>(ServiceLifetime.Singleton, key, mode);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class HostedServiceAttribute() : LifetimeAttribute<object>(ServiceLifetime.Singleton, RegistrationMode.Add);

/// <summary>
/// Specifies configuration binding behavior for a class.
/// This attribute is used to bind configuration keys to objects
/// </summary>
/// <param name="configKey">
/// <para>
/// When <see langword="null"/>, the annotated class name is used.
/// </para>
/// When empty, the configuration root is used, and the <c>errorOnUnknownConfiguration</c> flag is disregarded.
/// </param>
/// <param name="validateAnnotations">
/// Indicates whether data annotation attributes should be validated after binding. Default is <c>true</c>.
/// </param>
/// <param name="errorOnUnknownConfiguration">
/// Indicates whether an exception should be thrown if a configuration key is found
/// that does not map to a property on the target model. Default is <c>true</c>.
/// </param>
/// <param name="bindNonPublicProperties">
/// Indicates whether non-public properties (e.g., private setters) should be bound from the configuration source. Default is <c>true</c>.
/// </param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class ConfigAttribute(
    string? configKey = null,
    bool validateAnnotations = true,
    bool errorOnUnknownConfiguration = true,
    bool bindNonPublicProperties = true)
    : SingletonAttribute<object>
{
    [Sensitive(false, Justification = "Configuration section name, not its value.")]
    public string? ConfigKey { get; } = configKey;
    public bool ValidateAnnotations { get; } = validateAnnotations;
    public bool BindNonPublicProperties { get; } = bindNonPublicProperties;
    public bool ErrorOnUnknownConfiguration { get; } = errorOnUnknownConfiguration;
}

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class ConfigRootAttribute(bool validateAnnotations = true, bool bindNonPublicProperties = true)
    : ConfigAttribute(string.Empty, validateAnnotations, false, bindNonPublicProperties);
