using System.Runtime.CompilerServices;
using DRN.Framework.Utils.Data.Validation;
using DRN.Framework.Utils.Logging;
using Microsoft.Extensions.DependencyInjection;

namespace DRN.Framework.Utils.DependencyInjection;

public static class ServiceProviderExtensions
{
    private readonly record struct ServiceRegistration(Type ServiceType,
        [property: Sensitive(false, Justification = "Dependency injection service selector.")] object? ServiceKey)
    {
        public void ResolveRequired(IServiceProvider provider)
        {
            if (ServiceKey is null)
                provider.GetRequiredService(ServiceType);
            else
                provider.GetRequiredKeyedService(ServiceType, ServiceKey);
        }

        public void ValidateImplementations(IServiceProvider provider, ServiceDescriptor[]? descriptors)
        {
            var collectionType = typeof(IEnumerable<>).MakeGenericType(ServiceType);
            var services = (IEnumerable<object?>?)Resolve(provider, collectionType)
                ?? throw ExceptionFor.Configuration($"A registration for '{collectionType}' returned null.");
            var found = false;
            foreach (var service in services)
            {
                EnsureNotNull(service);
                found = true;
            }

            // Without descriptors the collection may omit the direct registration.
            if (descriptors is null || HasExplicitCollection(descriptors, collectionType))
                ValidateDirectImplementation(provider);
            else if (!found)
                ResolveRequired(provider);
        }

        private object? Resolve(IServiceProvider provider, Type type) =>
            ServiceKey is null ? provider.GetService(type) : provider.GetKeyedService(type, ServiceKey);

        private bool HasExplicitCollection(ServiceDescriptor[] descriptors, Type collectionType)
        {
            foreach (var descriptor in descriptors)
            {
                if (descriptor.ServiceType != collectionType && descriptor.ServiceType != typeof(IEnumerable<>)) continue;
                if (Equals(descriptor.ServiceKey, ServiceKey) || (ServiceKey != null && descriptor.ServiceKey == KeyedService.AnyKey))
                    return true;
            }

            return false;
        }

        private void ValidateDirectImplementation(IServiceProvider provider)
        {
            // Required resolution treats a null factory result as a missing registration.
            var registered = ServiceKey is null
                ? provider.GetService<IServiceProviderIsService>()?.IsService(ServiceType)
                : provider.GetService<IServiceProviderIsKeyedService>()?.IsKeyedService(ServiceType, ServiceKey);
            if (registered != true)
            {
                ResolveRequired(provider);
                return;
            }

            EnsureNotNull(Resolve(provider, ServiceType));
        }

        private void EnsureNotNull(object? service)
        {
            if (service is null)
                throw ExceptionFor.Configuration($"A registration for '{ServiceType}' returned null.");
        }
    }

    /// <summary>
    /// Resolves all services registered by attributes to make sure they are resolvable at startup time.
    /// </summary>
    public static async Task ValidateServicesAddedByAttributesAsync(this IServiceProvider rootServiceProvider, IScopedLog? scopedLog = null,
        Func<LifetimeAttribute, bool>? ignore = null)
    {
        await using var scope = rootServiceProvider.CreateAsyncScope();
        var serviceProvider = scope.ServiceProvider;
        var appSettings = serviceProvider.GetRequiredService<IAppSettings>();

        if (appSettings.Features.ApplicationStartedBy != null)
            scopedLog?.Add(nameof(appSettings.Features.ApplicationStartedBy), appSettings.Features.ApplicationStartedBy);

        if (appSettings.DevelopmentSettings.SkipValidation)
            return;

        var containers = GetValidationContainers(serviceProvider, out var descriptors);
        var lifetimeAttributes = containers.SelectMany(container => container.LifetimeAttributes)
            .Where(attribute => ignore?.Invoke(attribute) != true && attribute is not HostedServiceAttribute)
            .ToArray();
        var attributeSpecifiedModules = containers.SelectMany(container => container.AttributeSpecifiedModules).ToArray();
        ValidateRegistrations(serviceProvider, lifetimeAttributes, descriptors);

        foreach (var module in attributeSpecifiedModules)
        {
            foreach (var descriptor in module.ServiceDescriptors)
            {
                var service = descriptor.IsKeyedService
                    ? serviceProvider.GetRequiredKeyedService(descriptor.ServiceType, descriptor.ServiceKey)
                    : serviceProvider.GetRequiredService(descriptor.ServiceType);
                await module.ModuleAttribute.PostStartupValidationAsync(service, serviceProvider, scopedLog);
            }
        }
    }

    private static void ValidateRegistrations(IServiceProvider serviceProvider, LifetimeAttribute[] lifetimeAttributes,
        ServiceDescriptor[]? descriptors)
    {
        var multiRegistrationGroups = lifetimeAttributes
            .Where(attribute => attribute.Mode is RegistrationMode.Add or RegistrationMode.Replace)
            .Select(attribute => new ServiceRegistration(attribute.ServiceType, attribute.Key))
            .ToHashSet();
        var validated = new HashSet<ServiceRegistration>();

        foreach (var attribute in lifetimeAttributes)
        {
            if (attribute is ConfigAttribute config)
            {
                ValidateConfig(serviceProvider, config);
                continue;
            }

            var registration = new ServiceRegistration(attribute.ServiceType, attribute.Key);
            if (!validated.Add(registration)) continue;

            if (multiRegistrationGroups.Contains(registration))
                registration.ValidateImplementations(serviceProvider, descriptors);
            else
                registration.ResolveRequired(serviceProvider);
        }
    }

    internal static DrnServiceContainer[] GetValidationContainers(this IServiceProvider provider) =>
        GetValidationContainers(provider, out _);

    private static DrnServiceContainer[] GetValidationContainers(IServiceProvider provider, out ServiceDescriptor[]? descriptors)
    {
        var builtInScope = provider.GetType().Assembly == typeof(ServiceProvider).Assembly;
        descriptors = builtInScope ? GetProviderDescriptors(provider) : null;
        var selected = provider.GetServices<DrnServiceContainer>().ToArray();
        if (!builtInScope && selected.Length != 0) return selected;

        // Forwarded descriptors can recover hidden containers, but cannot describe a wrapper's service selection.
        var containerDescriptors = builtInScope ? descriptors : GetProviderDescriptors(provider);
        // An open IEnumerable<> can hide the singleton instances registered by AddServices.
        if (containerDescriptors is null ||
            !containerDescriptors.Any(d => !d.IsKeyedService && d.ServiceType == typeof(IEnumerable<>)) ||
            containerDescriptors.Any(d => !d.IsKeyedService && d.ServiceType == typeof(IEnumerable<DrnServiceContainer>)))
            return selected;

        var registered = containerDescriptors
            .Where(d => !d.IsKeyedService && d.ServiceType == typeof(DrnServiceContainer))
            .Select(d => d.ImplementationInstance)
            .OfType<DrnServiceContainer>();
        return selected.Union<DrnServiceContainer>(registered, ReferenceEqualityComparer.Instance).ToArray();
    }

    private const string CallSiteFactoryName = "Microsoft.Extensions.DependencyInjection.ServiceLookup.CallSiteFactory";

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Descriptors")]
    private static extern ServiceDescriptor[] GetDescriptors(
        [UnsafeAccessorType(CallSiteFactoryName + ", Microsoft.Extensions.DependencyInjection")] object factory);

    private static ServiceDescriptor[]? GetProviderDescriptors(IServiceProvider provider)
    {
        var lookup = provider.GetService<IServiceProviderIsService>();
        if (lookup is null || lookup.GetType().Assembly != typeof(ServiceProvider).Assembly || lookup.GetType().FullName != CallSiteFactoryName)
            return null;

        try
        {
            return GetDescriptors(lookup);
        }
        catch (MissingMethodException)
        {
            // A different Microsoft DI version may no longer expose this internal getter.
            return null;
        }
    }

    private static void ValidateConfig(IServiceProvider serviceProvider, ConfigAttribute attribute)
    {
        var config = serviceProvider.GetRequiredService(attribute.ImplementationType);
        if (attribute.ValidateAnnotations)
            config.ValidateConfiguration(
                $"Startup Validation for {attribute.ImplementationType.FullName} triggered by {nameof(ConfigAttribute)}.{nameof(ConfigAttribute.ValidateAnnotations)}");
    }
}
