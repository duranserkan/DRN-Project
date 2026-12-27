using DRN.Framework.Utils.Data.Validation;
using DRN.Framework.Utils.Logging;
using Microsoft.Extensions.DependencyInjection;

namespace DRN.Framework.Utils.DependencyInjection;

public static class ServiceProviderExtensions
{
    private readonly record struct ServiceRegistration(Type ServiceType,
        [property: Sensitive(false, Justification = "Dependency injection service selector.")] object? ServiceKey)
    {
        private IEnumerable<object?> ResolveAll(IServiceProvider provider, Type type) =>
            ServiceKey is null ? provider.GetServices(type) : provider.GetKeyedServices(type, ServiceKey);

        public void ResolveRequired(IServiceProvider provider)
        {
            if (ServiceKey is null)
                provider.GetRequiredService(ServiceType);
            else
                provider.GetRequiredKeyedService(ServiceType, ServiceKey);
        }

        public void ValidateImplementations(IServiceProvider provider)
        {
            // Only explicitly registered collections appear as elements of IEnumerable<IEnumerable<T>>.
            // They can return different services from a direct request for T.
            var collectionType = typeof(IEnumerable<>).MakeGenericType(ServiceType);
            IEnumerable<object?>? explicitCollection = null;
            foreach (var collection in ResolveAll(provider, collectionType))
                explicitCollection = (IEnumerable<object?>?)collection
                    ?? throw ExceptionFor.Configuration($"A registration for '{collectionType}' returned null.");

            var services = explicitCollection ?? ResolveAll(provider, ServiceType);
            var found = false;
            foreach (var service in services)
            {
                EnsureNotNull(service);
                found = true;
            }

            if (explicitCollection != null)
                ValidateDirectImplementation(provider);
            else if (!found)
                ResolveRequired(provider);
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

            EnsureNotNull(ServiceKey is null ? provider.GetService(ServiceType) : provider.GetKeyedService(ServiceType, ServiceKey));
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

        var containers = serviceProvider.GetServices<DrnServiceContainer>().ToArray();
        var lifetimeAttributes = containers.SelectMany(container => container.LifetimeAttributes)
            .Where(attribute => ignore?.Invoke(attribute) != true && attribute is not HostedServiceAttribute)
            .ToArray();
        var attributeSpecifiedModules = containers.SelectMany(container => container.AttributeSpecifiedModules).ToArray();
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
                registration.ValidateImplementations(serviceProvider);
            else
                registration.ResolveRequired(serviceProvider);
        }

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

    private static void ValidateConfig(IServiceProvider serviceProvider, ConfigAttribute attribute)
    {
        var config = serviceProvider.GetRequiredService(attribute.ImplementationType);
        if (attribute.ValidateAnnotations)
            config.ValidateConfiguration(
                $"Startup Validation for {attribute.ImplementationType.FullName} triggered by {nameof(ConfigAttribute)}.{nameof(ConfigAttribute.ValidateAnnotations)}");
    }
}
