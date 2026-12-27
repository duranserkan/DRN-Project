using DRN.Framework.SharedKernel;
using DRN.Framework.Testing.Extensions;
using DRN.Framework.Utils.DependencyInjection;
using DRN.Framework.Utils.DependencyInjection.Attributes;

namespace DRN.Framework.Testing.Contexts;

public class MethodContext(MethodInfo testMethod)
{
    private readonly Lock _tempPathLock = new();
    private volatile string? _tempPath;
    private volatile bool _isDeleted;

    public MethodInfo TestMethod { get; } = testMethod;
    public IReadOnlyList<object> Data { get; private set; } = [];
    public IReadOnlyList<SubstitutePair> SubstitutePairs { get; private set; } = [];

    public string GetTestFolderLocation()
    {
        var testClass = TestMethod.ReflectedType!;
        var assemblyName = testClass.Assembly.GetName().Name ?? "";
        var relativePathToTest = testClass.Namespace!.Remove(0, assemblyName.Length).TrimStart('.').Replace('.', Path.DirectorySeparatorChar);
        var testFolder = Path.Combine(Path.GetDirectoryName(testClass.Assembly.Location) ?? "", relativePathToTest);

        return testFolder;
    }

    public string GetTempPath()
    {
        if (_isDeleted)
            throw new ObjectDisposedException(nameof(MethodContext), "The test context has been disposed and the temporary path has been deleted.");

        if (_tempPath != null)
            return _tempPath;

        lock (_tempPathLock)
        {
            if (_isDeleted)
                throw new ObjectDisposedException(nameof(MethodContext), "The test context has been disposed and the temporary path has been deleted.");

            return _tempPath ??= CreateTempPath();
        }
    }

    internal void DeleteTempPath()
    {
        lock (_tempPathLock)
        {
            _isDeleted = true;

            if (string.IsNullOrWhiteSpace(_tempPath))
                return;

            if (Directory.Exists(_tempPath))
                Directory.Delete(_tempPath, true);

            _tempPath = null;
        }
    }

    private string CreateTempPath()
    {
        var testClass = TestMethod.ReflectedType;
        var testClassPath = (testClass?.FullName ?? TestMethod.Name).Replace('.', Path.DirectorySeparatorChar);
        var tempPath = Path.Combine(AppConstants.TempPath, testClassPath, TestMethod.Name, Guid.NewGuid().ToString("N"));

        if (Directory.Exists(tempPath)) Directory.Delete(tempPath, true);
        Directory.CreateDirectory(tempPath);

        return tempPath;
    }

    internal void SetTestData(object[] dataRow)
    {
        Data = dataRow;
        SubstitutePairs = dataRow.GetSubstitutePairs();
    }

    internal void ReplaceSubstitutedInterfaces(IServiceCollection serviceCollection)
    {
        if (SubstitutePairs.Count == 0) return;

        using var provider = serviceCollection.BuildServiceProvider();
        var mappings = provider.GetService<DrnServiceContainerCollection>()?.ServiceTypeAndLifetimeMappings;
        foreach (var grouping in SubstitutePairs.GroupBy(p => p.InterfaceType))
        {
            var registration = mappings?.GetValueOrDefault(grouping.Key);
            if (registration?.HasKey == true) registration = null;

            var lifetime = PrepareSubstitutes(serviceCollection, grouping.Key, registration);
            foreach (var pair in grouping)
                serviceCollection.Add(new SubstituteDescriptor(pair, lifetime));
        }
    }

    private static ServiceLifetime? PrepareSubstitutes(IServiceCollection services, Type type, LifetimeAttribute? registration)
    {
        var replace = registration?.Mode is RegistrationMode.TryAdd or RegistrationMode.Replace;
        ServiceLifetime? lifetime = null;
        ServiceLifetime? previousLifetime = null;
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var descriptor = services[i];
            if (descriptor.ServiceType != type || descriptor.IsKeyedService) continue;

            if (descriptor is SubstituteDescriptor previous)
                previousLifetime ??= previous.RegisteredLifetime;
            else
            {
                lifetime ??= descriptor.Lifetime;
                if (!replace) continue;
            }

            services.RemoveAt(i);
        }

        // Retain a manual lifetime across replacements, but let a later registration supersede the scoped fallback.
        if (replace) lifetime ??= previousLifetime;
        return lifetime ?? registration?.ServiceLifetime;
    }

    private sealed class SubstituteDescriptor(SubstitutePair pair, ServiceLifetime? registeredLifetime)
        : ServiceDescriptor(pair.InterfaceType, _ => pair.Implementation, registeredLifetime ?? ServiceLifetime.Scoped)
    {
        public ServiceLifetime? RegisteredLifetime { get; } = registeredLifetime;
    }
}
