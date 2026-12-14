using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using DRN.Framework.Utils.Logging.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace DRN.Framework.Utils.DependencyInjection;

public static class ServiceCollectionExtensions
{
    private static readonly ConditionalWeakTable<Assembly, AssemblyScanMetadata> AssemblyScanMetadataCache = [];

    /// <summary>
    /// Registers attributed services from the assembly containing the call.
    /// </summary>
    /// <remarks>
    /// The SharedKernel generator binds direct C# calls at compile time. Other calls use runtime
    /// caller detection, which inlining can affect. Pass an explicit assembly to select a fixed target.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static DrnServiceContainer AddServicesWithAttributes(this IServiceCollection sc)
        => sc.AddServicesWithAttributes(Assembly.GetCallingAssembly());

    /// <summary>
    /// Scans implementations with LifetimeAttributes in the specified assembly and adds them to the service collection.
    /// </summary>
    public static DrnServiceContainer AddServicesWithAttributes(this IServiceCollection sc, Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        if (assembly != typeof(AppSettings).Assembly)
            sc.AddDrnUtils();

        var container = CreateDrnServiceContainer(assembly);
        return container.AddServices(sc);
    }

    private static DrnServiceContainer CreateDrnServiceContainer(Assembly assembly)
    {
        // TODO: Use generated registrations when available and keep this scan for assemblies without them.
        // Preserve diagnostic classification for all types, including those that are never registered as services.
        var metadata = AssemblyScanMetadataCache.GetValue(assembly, static scannedAssembly =>
        {
            var types = scannedAssembly.GetTypes();
            DiagnosticTypeMetadata.Register(scannedAssembly, types);
            var lifetimeTypes = types
                .Where(type => LifetimeAttribute.HasLifetime(type) && !ServiceRegistrationAttribute.HasServiceCollectionModule(type))
                .ToArray();
            var serviceRegistrationTypes = types
                .Where(ServiceRegistrationAttribute.HasServiceCollectionModule)
                .ToArray();

            return new AssemblyScanMetadata(Array.AsReadOnly(lifetimeTypes), Array.AsReadOnly(serviceRegistrationTypes));
        });

        var lifetimeAttributes = metadata.LifetimeTypes.Select(LifetimeAttribute.GetLifetime).ToArray();

        return new DrnServiceContainer(assembly, lifetimeAttributes, metadata.ServiceRegistrationTypes);
    }

    private sealed record AssemblyScanMetadata(ReadOnlyCollection<Type> LifetimeTypes, ReadOnlyCollection<Type> ServiceRegistrationTypes);
}
