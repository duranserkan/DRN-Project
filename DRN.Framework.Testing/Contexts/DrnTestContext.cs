using System.Diagnostics.CodeAnalysis;
using DRN.Framework.Testing.Contexts.Application;
using DRN.Framework.Testing.Contexts.Startup;
using DRN.Framework.Testing.Providers;
using DRN.Framework.Utils;
using DRN.Framework.Utils.Configurations;
using DRN.Framework.Utils.DependencyInjection;
using Flurl.Http.Testing;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.Logging;
using DRN.Framework.Utils.Concurrency;

namespace DRN.Framework.Testing.Contexts;

/// <summary>
/// Test context that contains a slim Service Collection so that you can add your dependencies and build a service provider.
/// It disposes itself automatically at the end of the test.
/// </summary>
[SuppressMessage("ReSharper", "MemberCanBePrivate.Global")]
public class DrnTestContext : IDisposable, IKeyedServiceProvider
{
    static DrnTestContext() => UtilsConventionBuilder.BuildConvention();

    private readonly Lazy<HttpTest> _flurlHttpTest = new(() => new HttpTest());
    private readonly List<IConfigurationSource> _configurationSources = [];
    private ServiceProvider? _ownedServiceProvider;
    private IServiceProvider? _applicationServiceProvider;
    private bool _disposed;

    /// <summary>
    /// Test context that contains a slim Service Collection so that you can add your dependencies and build a service provider.
    /// It disposes itself automatically at the end of the test.
    /// </summary>
    public DrnTestContext(MethodInfo testMethod)
    {
        StartupJobRunner.TriggerStartupJobs(testMethod, GetType());
        MethodContext = new MethodContext(testMethod);
        ContainerContext = new ContainerContext(this);
        ApplicationContext = new ApplicationContext(this);
        AddToConfiguration(nameof(DrnAppFeatures), nameof(DrnAppFeatures.ApplicationStartedBy), MethodContext.TestMethod.Name);
    }

    /// <summary>
    /// Test context that contains a slim Service Collection so that you can add your dependencies and build a service provider.
    /// It disposes itself automatically at the end of the test.
    /// </summary>
    internal DrnTestContext(MethodInfo testMethod, bool triggerStartUp)
    {
        if (triggerStartUp)
            StartupJobRunner.TriggerStartupJobs(testMethod, GetType());
        MethodContext = new MethodContext(testMethod);
        ContainerContext = new ContainerContext(this);
        ApplicationContext = new ApplicationContext(this);

        var initiatorName = testMethod.DeclaringType == null ? testMethod.Name : $"{testMethod.DeclaringType.Name}.{MethodContext.TestMethod.Name}";
        AddToConfiguration(nameof(DrnAppFeatures), nameof(DrnAppFeatures.ApplicationStartedBy), initiatorName);
    }

    public MethodContext MethodContext { get; }
    public ContainerContext ContainerContext { get; }
    public ApplicationContext ApplicationContext { get; }
    public ServiceCollection ServiceCollection { get; internal set; } = [];
    public HttpTest FlurlHttpTest => _flurlHttpTest.Value;
    internal Lazy<HttpTest> FlurlHttpTestLazy => _flurlHttpTest;
    internal bool HasOwnedServiceProvider => _ownedServiceProvider != null;

    // All shared PostgreSQL bindings replace this context's configuration and temporary provider.
    internal SemaphoreSlim PostgresBindingLock { get; } = new(1, 1);

    /// <summary>
    /// Creates a service provider from test context service collection
    /// Init this within test method to capture name of the test
    /// It includes logging and IAppSettings by default.
    /// More default services will be added by default as the drn framework develops
    /// </summary>
    public ServiceProvider BuildServiceProvider(string appSettingsName = SettingsProvider.ConventionSettingsName)
    {
        //dispose previously initiated sp to create new
        DisposeOwnedServiceProvider();
        ServiceCollection.AddDrnUtils();
        MethodContext.ReplaceSubstitutedInterfaces(ServiceCollection);

        var configuration = BuildConfigurationRoot(appSettingsName);
        _ownedServiceProvider = ServiceCollection
            .AddSingleton<IConfiguration>(_ => configuration)
            .AddLogging(logging => { logging.ClearProviders(); })
            .BuildServiceProvider(false);

        return _ownedServiceProvider;
    }

    internal void UseApplicationServiceProvider(IServiceProvider serviceProvider) =>
        _applicationServiceProvider = serviceProvider;

    internal void ClearApplicationServiceProvider() => _applicationServiceProvider = null;

    internal void OverrideServiceCollection(IServiceCollection serviceCollection)
    {
        if (serviceCollection is ServiceCollection sc)
            ServiceCollection = sc;
    }

    public async Task ValidateServicesAsync() => await this.ValidateServicesAddedByAttributesAsync();

    public IConfigurationRoot BuildConfigurationRoot(string appSettingsName = SettingsProvider.ConventionSettingsName)
    {
        var configuration = SettingsProvider.GetConfiguration(appSettingsName, MethodContext.GetTestFolderLocation(),
            _configurationSources, ServiceCollection);
        var configurationRoot = (IConfigurationRoot)configuration;

        return configurationRoot;
    }

    /// <summary>
    /// It can be used to verify selected app settings file.
    /// Make sure the settings file is copied to output directory.
    /// </summary>
    public DataProviderResultDataPath GetSettingsPath(string appSettingsName = SettingsProvider.ConventionSettingsName) =>
        SettingsProvider.GetSettingsPath(appSettingsName, MethodContext.GetTestFolderLocation());

    /// <summary>
    /// It can be used to verify selected app settings file.
    /// Make sure the settings file is copied to output directory.
    /// </summary>
    public DataProviderResult GetSettingsData(string appSettingsName = SettingsProvider.ConventionSettingsName) =>
        SettingsProvider.GetSettingsData(appSettingsName, MethodContext.GetTestFolderLocation());

    public DataProviderResult GetData(string pathRelativeToDataFolder, string? conventionDirectory = null) =>
        DataProvider.Get(pathRelativeToDataFolder, MethodContext.GetTestFolderLocation(), conventionDirectory);

    public string GetTempPath() => MethodContext.GetTempPath();

    public ConfigurationDebugViewSummary GetConfigurationDebugView()
    {
        var configurationRoot = BuildConfigurationRoot();
        using var appSettings = new AppSettings(configurationRoot);
        var debugView = new ConfigurationDebugView(appSettings);
        return new ConfigurationDebugViewSummary(debugView);
    }

    public void AddToConfiguration(object toBeSerialized)
        => _configurationSources.Add(new ObjectToJsonConfigurationSource(toBeSerialized));

    public void AddToConfiguration(IConfigurationSource source) => _configurationSources.Add(source);

    public void AddToConfiguration(string sectionKey, string key, string value) => AddToConfiguration($"{sectionKey}:{key}", value);

    public void AddToConfiguration(string key, string value)
    {
        var configurationSource = new MemoryConfigurationSource
        {
            InitialData = [new KeyValuePair<string, string?>(key, value)]
        };
        AddToConfiguration(configurationSource);
    }

    public object? GetService(Type serviceType)
    {
        return GetCurrentServiceProvider().GetService(serviceType);
    }

    public object? GetKeyedService(Type serviceType, object? serviceKey)
    {
        return GetCurrentServiceProvider().GetKeyedService(serviceType, serviceKey);
    }

    public object GetRequiredKeyedService(Type serviceType, object? serviceKey)
    {
        return GetCurrentServiceProvider().GetRequiredKeyedService(serviceType, serviceKey);
    }

    public override string ToString() => "drnTestContext";

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    private IServiceProvider GetCurrentServiceProvider() =>
        _applicationServiceProvider ?? _ownedServiceProvider ?? BuildServiceProvider();

    internal void DisposeOwnedServiceProvider()
    {
        var ownedServiceProvider = _ownedServiceProvider;
        _ownedServiceProvider = null;
        ownedServiceProvider?.Dispose();
    }

    internal async ValueTask DisposeOwnedServiceProviderAsync()
    {
        var ownedServiceProvider = _ownedServiceProvider;
        if (ownedServiceProvider != null)
        {
            await ownedServiceProvider.DisposeAsync();
            LockUtils.TrySetIfEqual(ref _ownedServiceProvider, null, ownedServiceProvider);
        }
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed) return;
        _disposed = true;

        if (!disposing) return;

        var exceptions = new List<Exception>();

        SafeExecute(ApplicationContext.Dispose, exceptions);
        if (ApplicationContext.HasCreatedApplication)
            SafeExecute(ApplicationContext.Dispose, exceptions);

        SafeExecute(DisposeOwnedServiceProvider, exceptions);
        SafeExecute(() =>
        {
            if (!ServiceCollection.IsReadOnly) ServiceCollection = [];
        }, exceptions);
        SafeExecute(ContainerContext.Dispose, exceptions);
        SafeExecute(PostgresBindingLock.Dispose, exceptions);

        if (_flurlHttpTest.IsValueCreated)
            SafeExecute(FlurlHttpTest.Dispose, exceptions);

        SafeExecute(MethodContext.DeleteTempPath, exceptions);

        if (exceptions.Count > 0)
            throw new AggregateException("One or more errors occurred during test context disposal.", exceptions);
    }

    private static void SafeExecute(Action action, List<Exception> exceptions)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            exceptions.Add(ex);
        }
    }
}
