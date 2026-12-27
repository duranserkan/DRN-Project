namespace DRN.Framework.Utils.DependencyInjection;

[Singleton<DrnServiceContainerCollection>]
public class DrnServiceContainerCollection
{
    public DrnServiceContainerCollection(IEnumerable<DrnServiceContainer> serviceContainers)
    {
        ServiceContainers = serviceContainers.ToArray();
        ServiceTypeAndLifetimeMappings = [];
        foreach (var attribute in ServiceContainers.SelectMany(container => container.LifetimeAttributes))
        {
            var type = attribute.ServiceType;
            if (ServiceTypeAndLifetimeMappings.TryAdd(type, attribute) || attribute.HasKey) continue;

            // Prefer the default binding. A later TryAdd cannot displace an existing one.
            if (ServiceTypeAndLifetimeMappings[type].HasKey || attribute.Mode != RegistrationMode.TryAdd)
                ServiceTypeAndLifetimeMappings[type] = attribute;
        }
    }

    public IReadOnlyList<DrnServiceContainer> ServiceContainers { get; }

    public Dictionary<Type, LifetimeAttribute> ServiceTypeAndLifetimeMappings { get; }
}
