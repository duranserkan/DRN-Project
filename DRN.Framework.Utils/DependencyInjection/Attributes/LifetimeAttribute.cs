using DRN.Framework.SharedKernel.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace DRN.Framework.Utils.DependencyInjection.Attributes;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public abstract class LifetimeAttribute(ServiceLifetime serviceLifetime, Type serviceType, bool tryAdd, object? key)
    : Attribute
{
    public ServiceLifetime ServiceLifetime { get; } = serviceLifetime;
    public Type ServiceType { get; } = serviceType;
    public Type ImplementationType { get; internal set; } = serviceType; //will be overridden by implementation when assembly scanning performed
    public bool TryAdd { get; } = tryAdd;
    [Sensitive(false, Justification = "Dependency injection service selector.")]
    public object? Key { get; } = key;
    [Sensitive(false, Justification = "Whether the registration has a service selector.")]
    public bool HasKey => Key != null;
    //todo: add replace

    public static bool HasLifetime(Type type) =>
        type is { IsAbstract: false, IsClass: true, IsVisible: true } && GetLifetimeAttributes(type, true).Any();

    public static LifetimeAttribute GetLifetime(Type type)
    {
        // TODO: Generate fresh lifetime attributes per container and check transient-only contracts from type symbols.
        var attributes = GetLifetimeAttributes(type, false).ToArray();
        if (attributes.Length == 0)
            attributes = GetLifetimeAttributes(type, true).ToArray();

        var attribute = attributes.Single();
        if (attribute.ServiceLifetime != ServiceLifetime.Transient &&
            (typeof(IDomainService).IsAssignableFrom(type) || type.GetInterfaces().Any(IsSourceKnownService)))
            throw new ConfigurationException($"Service '{type.FullName}' must be registered as transient.");
        attribute.ImplementationType = type;

        return attribute;
    }

    private static IEnumerable<LifetimeAttribute> GetLifetimeAttributes(Type type, bool inherit) =>
        type.GetCustomAttributes(inherit).OfType<LifetimeAttribute>();

    private static bool IsSourceKnownService(Type contract) =>
        contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(ISourceKnownService<>);
}

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class LifetimeAttribute<TService>(ServiceLifetime serviceLifetime, bool tryAdd = true, object? key = null)
    : LifetimeAttribute(serviceLifetime, typeof(TService), tryAdd, key);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class LifetimeWithKeyAttribute<TService>(ServiceLifetime serviceLifetime, object key, bool tryAdd = true)
    : LifetimeAttribute(serviceLifetime, typeof(TService), tryAdd, key);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class ScopedAttribute<TService>(bool tryAdd = true) : LifetimeAttribute<TService>(ServiceLifetime.Scoped, tryAdd);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class ScopedWithKeyAttribute<TService>(object key, bool tryAdd = true) : LifetimeWithKeyAttribute<TService>(ServiceLifetime.Scoped, key, tryAdd);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class TransientAttribute<TService>(bool tryAdd = true) : LifetimeAttribute<TService>(ServiceLifetime.Transient, tryAdd);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class TransientWithKeyAttribute<TService>(object key, bool tryAdd = true) : LifetimeWithKeyAttribute<TService>(ServiceLifetime.Transient, key, tryAdd);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class SingletonAttribute<TService>(bool tryAdd = true) : LifetimeAttribute<TService>(ServiceLifetime.Singleton, tryAdd);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class SingletonWithKeyAttribute<TService>(object key, bool tryAdd = true) : LifetimeWithKeyAttribute<TService>(ServiceLifetime.Singleton, key, tryAdd);

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class HostedServiceAttribute() : LifetimeAttribute<object>(ServiceLifetime.Singleton, false);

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
