using System.Diagnostics.CodeAnalysis;
using DRN.Framework.Hosting.DrnProgram;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using NLog;
using NLog.Config;
using NLog.Web;
using LogLevel = NLog.LogLevel;

namespace DRN.Framework.Testing.Contexts.Application;

public sealed class ApplicationContext(DrnTestContext testContext) : IDisposable
{
    private readonly Dictionary<Type, IDisposable> _factories = [];
    private readonly List<IDisposable> _pendingDisposals = [];
    private int _creatingApplication;
    private ServiceDescriptor[]? _initialServiceDescriptors;

    /// <summary>
    /// In-memory router handler that dispatches HTTP requests across hosted applications.
    /// Owned and disposed by <see cref="ApplicationContext"/>. When creating custom <see cref="HttpClient"/>
    /// instances wrapping this handler directly, specify <c>disposeHandler: false</c> to prevent premature router disposal.
    /// </summary>
    public ApplicationContextRouterHandler RouterHandler { get; } = new();

    internal static ITestOutputHelper? ResolveOutputHelper(ITestOutputHelper? supplied = null, bool debuggerOnly = true) =>
        ApplicationContextHelper.ResolveOutputHelper(supplied, debuggerOnly);

    public WebApplicationFactory<TEntryPoint> CreateApplication<TEntryPoint>(
        Action<IWebHostBuilder>? webHostConfigurator = null,
        params string[] additionalAddresses)
        where TEntryPoint : DrnProgramBase<TEntryPoint>, IDrnProgram, new()
    {
        var outputHelper = ResolveOutputHelper();
        return CreateApplicationCore<TEntryPoint>(outputHelper, webHostConfigurator, additionalAddresses);
    }

    /// <summary>
    /// Creates an application and registers custom service names or address aliases in the in-memory router.
    /// </summary>
    public WebApplicationFactory<TEntryPoint> CreateApplicationForService<TEntryPoint>(string serviceName, params string[] additionalServiceNames)
        where TEntryPoint : DrnProgramBase<TEntryPoint>, IDrnProgram, new()
    {
        string[] allAddresses = [serviceName, .. additionalServiceNames];
        return CreateApplication<TEntryPoint>(webHostConfigurator: null, additionalAddresses: allAddresses);
    }

    internal WebApplicationFactory<TEntryPoint> CreateApplicationCore<TEntryPoint>(
        ITestOutputHelper? outputHelper,
        Action<IWebHostBuilder>? webHostConfigurator = null,
        IEnumerable<string>? additionalAddresses = null)
        where TEntryPoint : DrnProgramBase<TEntryPoint>, IDrnProgram, new() =>
        RunSync(() => CreateApplicationCoreAsync<TEntryPoint>(outputHelper, webHostConfigurator, additionalAddresses));

    internal async Task<WebApplicationFactory<TEntryPoint>> CreateApplicationCoreAsync<TEntryPoint>(
        ITestOutputHelper? outputHelper,
        Action<IWebHostBuilder>? webHostConfigurator = null,
        IEnumerable<string>? additionalAddresses = null,
        bool bindDependencies = false)
        where TEntryPoint : DrnProgramBase<TEntryPoint>, IDrnProgram, new()
    {
        // Discovery and binding mutate the same service collection even across different programs.
        if (Interlocked.Exchange(ref _creatingApplication, 1) != 0)
            throw new InvalidOperationException("An application is already being created in this test context.");

        var previousServices = testContext.ServiceCollection;
        var previousInitialDescriptors = _initialServiceDescriptors;
        DrnWebApplicationFactory<TEntryPoint>? factory = null;
        try
        {
            factory = CreateApplicationFactory<TEntryPoint>(outputHelper, webHostConfigurator);
            // Binding mutates discovery registrations and startup can replace the entire collection.
            testContext.ServiceCollection = new ServiceCollection { previousServices };
            await factory.DiscoverServicesAsync(webHostConfigurator).ConfigureAwait(false);
            RegisterApplicationFactory(factory, additionalAddresses);
            if (bindDependencies)
            {
                await testContext.ContainerContext.BindExternalDependenciesAsync().ConfigureAwait(false);
                factory.Server.PreserveExecutionContext = true;
            }
            return factory;
        }
        catch (Exception creationException)
        {
            testContext.ServiceCollection = previousServices;
            _initialServiceDescriptors = previousInitialDescriptors;
            if (factory != null)
                DisposeFailedFactory(typeof(TEntryPoint), factory, creationException);
            throw;
        }
        finally
        {
            Volatile.Write(ref _creatingApplication, 0);
        }
    }

    internal static void RunSync(Func<Task> action)
    {
        var task = SynchronizationContext.Current is null
            ? action()
            : Task.Run(action);
        task.GetAwaiter().GetResult();
    }

    internal static T RunSync<T>(Func<Task<T>> action)
    {
        var task = SynchronizationContext.Current is null
            ? action()
            : Task.Run(action);
        return task.GetAwaiter().GetResult();
    }

    private DrnWebApplicationFactory<TEntryPoint> CreateApplicationFactory<TEntryPoint>(
        ITestOutputHelper? outputHelper,
        Action<IWebHostBuilder>? webHostConfigurator)
        where TEntryPoint : DrnProgramBase<TEntryPoint>, IDrnProgram, new()
    {
        DisposeFactory(typeof(TEntryPoint));

        _initialServiceDescriptors ??= testContext.ServiceCollection.ToArray();
        var initialServiceDescriptors = _initialServiceDescriptors;

        // register action to pass test context configuration to web application.
        // This will be triggered when TestServer or HttpClient requested until then further configurations can be added to test context configuration
        IConfiguration? factoryConfiguration = null;
        return new DrnWebApplicationFactory<TEntryPoint>(testContext, false, webHostBuilder =>
        {
            // Derived factories replay this configurator after the active provider changes to the parent host.
            var configuration = factoryConfiguration ??= testContext.BuildConfigurationRoot();
            webHostBuilder.UseConfiguration(configuration);
            webHostBuilder.ConfigureServices(services =>
            {
                services.Add(initialServiceDescriptors);
                services.AddSingleton<HttpMessageHandler>(_ => RouterHandler.CreateForwardingHandler());
                services.ConfigureAll<Microsoft.Extensions.Http.HttpClientFactoryOptions>(options =>
                {
                    options.HttpMessageHandlerBuilderActions.Add(builder => { builder.PrimaryHandler = RouterHandler.CreateForwardingHandler(); });
                });
            });

            webHostBuilder.ConfigureLogging(logging =>
            {
                logging.ClearProviders();
                if (outputHelper == null)
                    return;

                var testMethod = testContext.MethodContext.TestMethod;
                var testName = testMethod.DeclaringType != null
                    ? $"{testMethod.DeclaringType.Name}.{testMethod.Name}"
                    : testMethod.Name;

                // Create a custom NLog target that writes to the test output helper
                var testOutputTarget = new TestOutputTarget(outputHelper, testName);
                var config = new LoggingConfiguration();
                config.AddTarget(testOutputTarget);
                config.AddRule(LogLevel.Info, LogLevel.Fatal, testOutputTarget);

                var logFactory = new LogFactory();
                logFactory.Configuration = config;

                var options = new NLogAspNetCoreOptions()
                {
                    ReplaceLoggerFactory = false,
                    RemoveLoggerFactoryFilter = false
                };
                logging.AddNLogWeb(logFactory, options);
            });

            webHostConfigurator?.Invoke(webHostBuilder);
            webHostBuilder.ConfigureServices(services =>
            {
                testContext.OverrideServiceCollection(services);
                testContext.MethodContext.ReplaceSubstitutedInterfaces(services);
                testContext.ServiceCollection = new ServiceCollection { services };
            });
        });
    }

    private void RegisterApplicationFactory<TEntryPoint>(
        DrnWebApplicationFactory<TEntryPoint> factory,
        IEnumerable<string>? additionalAddresses)
        where TEntryPoint : DrnProgramBase<TEntryPoint>, IDrnProgram, new()
    {
        var extraAddresses = new List<string>(additionalAddresses ?? []);
        var config = testContext.BuildConfigurationRoot();
        using var configOwner = config as IDisposable;
        ApplicationContextHelper.DiscoverConfiguredAddresses(config, typeof(TEntryPoint), extraAddresses);

        _factories.Add(typeof(TEntryPoint), factory);
        RouterHandler.Register(typeof(TEntryPoint), () => factory.Server.CreateHandler(), extraAddresses);
    }

    internal void RegisterConfiguredAddresses(Type entryPointType, IConfiguration configuration)
    {
        var addresses = new List<string>();
        ApplicationContextHelper.DiscoverConfiguredAddresses(configuration, entryPointType, addresses);
        foreach (var address in addresses)
            RouterHandler.RegisterAddress(address, entryPointType);
    }

    /// <summary>
    /// Explicitly maps a hostname, port, or base URL to a registered application's in-memory <see cref="HttpMessageHandler"/>.
    /// </summary>
    public void MapAddress<TEntryPoint>(string address) where TEntryPoint : DrnProgramBase<TEntryPoint>, IDrnProgram, new() =>
        RouterHandler.RegisterAddress(address, typeof(TEntryPoint));

    /// <summary>
    /// Explicitly maps a hostname, port, or base URL to a specific <see cref="HttpMessageHandler"/>.
    /// </summary>
    public void MapAddress(string address, HttpMessageHandler handler) =>
        RouterHandler.RegisterAddress(address, handler);

    /// <summary>
    /// Most used defaults and bindings for testing an api endpoint gathered together with custom address bindings.
    /// </summary>
    public async Task<WebApplicationFactory<TEntryPoint>> CreateApplicationAndBindDependenciesAsync<TEntryPoint>(
        ITestOutputHelper? outputHelper = null,
        params string[] additionalAddresses) where TEntryPoint : DrnProgramBase<TEntryPoint>, IDrnProgram, new()
    {
        var resolvedOutputHelper = ResolveOutputHelper(outputHelper);
        return await CreateApplicationCoreAsync<TEntryPoint>(resolvedOutputHelper, additionalAddresses: additionalAddresses,
            bindDependencies: true);
    }

    /// <summary>
    /// Most used defaults and bindings for testing an api endpoint gathered together with custom service names.
    /// </summary>
    public async Task<WebApplicationFactory<TEntryPoint>> CreateApplicationAndBindDependenciesForServiceAsync<TEntryPoint>(
        string serviceName,
        params string[] additionalServiceNames) where TEntryPoint : DrnProgramBase<TEntryPoint>, IDrnProgram, new()
    {
        string[] allAddresses = [serviceName, .. additionalServiceNames];
        return await CreateApplicationAndBindDependenciesAsync<TEntryPoint>(outputHelper: null, additionalAddresses: allAddresses);
    }

    /// <summary>
    /// Creates a client using HTTPS or HTTP localhost defaults when client options are absent.
    /// Explicit client options take precedence over <paramref name="https"/>.
    /// </summary>
    /// <returns>HttpClient instead of FlurlClient to prevent flurl http test server collision</returns>
    public async Task<HttpClient> CreateClientAsync<TEntryPoint>(
        bool https = false,
        ITestOutputHelper? outputHelper = null,
        WebApplicationFactoryClientOptions? clientOptions = null,
        params string[] additionalAddresses) where TEntryPoint : DrnProgramBase<TEntryPoint>, IDrnProgram, new()
    {
        clientOptions ??= new WebApplicationFactoryClientOptions
        {
            BaseAddress = new UriBuilder(TestEnvironment.TestContextAddress)
            {
                Scheme = https ? Uri.UriSchemeHttps : Uri.UriSchemeHttp,
                Port = -1
            }.Uri
        };

        var application = await CreateApplicationAndBindDependenciesAsync<TEntryPoint>(outputHelper, additionalAddresses);
        var client = application.CreateClient(clientOptions);

        return client;
    }

    /// <summary>
    /// Most used defaults and bindings for testing an api endpoint gathered together with custom service names.
    /// </summary>
    public async Task<HttpClient> CreateClientForServiceAsync<TEntryPoint>(
        string serviceName,
        params string[] additionalServiceNames) where TEntryPoint : DrnProgramBase<TEntryPoint>, IDrnProgram, new()
    {
        string[] allAddresses = [serviceName, .. additionalServiceNames];
        return await CreateClientAsync<TEntryPoint>(outputHelper: null, clientOptions: null, additionalAddresses: allAddresses);
    }

    public WebApplicationFactory<TEntryPoint>? GetCreatedApplication<TEntryPoint>() where TEntryPoint : DrnProgramBase<TEntryPoint>, IDrnProgram, new()
        => _factories.TryGetValue(typeof(TEntryPoint), out var factory) && factory is WebApplicationFactory<TEntryPoint> application
            ? application
            : null;

    public IReadOnlyCollection<IDisposable> GetCreatedApplications() => _factories.Values.ToArray();

    internal bool HasCreatedApplication => _factories.Count > 0 || _pendingDisposals.Count > 0;

    internal void UseApplicationFactory<TEntryPoint>(IDisposable factory) where TEntryPoint : DrnProgramBase<TEntryPoint>, IDrnProgram, new()
        => _factories.Add(typeof(TEntryPoint), factory);

    internal void DisposeFailedFactory(Type type, IDisposable factory, Exception creationException)
    {
        if (ReferenceEquals(_factories.GetValueOrDefault(type), factory))
        {
            _factories.Remove(type);
            RouterHandler.Unregister(type);
        }

        try
        {
            factory.Dispose();
        }
        catch (Exception disposalException)
        {
            // Retry at teardown without making a failed application available to callers or the router.
            _pendingDisposals.Add(factory);
            throw new AggregateException(creationException, disposalException);
        }
    }

    private void DisposeFactory(Type type)
    {
        if (!_factories.Remove(type, out var factory))
            return;

        RouterHandler.Unregister(type);
        try
        {
            factory.Dispose();
        }
        catch
        {
            _factories[type] = factory;
            throw;
        }
    }

    [SuppressMessage("SonarQube", "S3877", Justification = "ApplicationContext intentionally surfaces disposal exceptions to ensure test teardown failures are not silently swallowed.")]
    [SuppressMessage("Design", "CA1065:Do not raise exceptions in unexpected locations", Justification = "ApplicationContext intentionally surfaces disposal exceptions to ensure test teardown failures are not silently swallowed.")]
    public void Dispose()
    {
        var factories = _factories.ToArray();
        var hadFactories = HasCreatedApplication;
        _factories.Clear();
        RouterHandler.Clear();
        var exceptions = new List<Exception>();

        foreach (var (type, factory) in factories)
        {
            try
            {
                factory.Dispose();
            }
            catch (Exception ex)
            {
                _factories[type] = factory;
                exceptions.Add(ex);
            }
        }

        for (var i = _pendingDisposals.Count - 1; i >= 0; i--)
        {
            try
            {
                _pendingDisposals[i].Dispose();
                _pendingDisposals.RemoveAt(i);
            }
            catch (Exception ex)
            {
                exceptions.Add(ex);
            }
        }

        try
        {
            if (_initialServiceDescriptors != null && !HasCreatedApplication)
            {
                testContext.ServiceCollection = new ServiceCollection { _initialServiceDescriptors };
                _initialServiceDescriptors = null;
            }

            testContext.ClearApplicationServiceProvider();
        }
        catch (Exception ex)
        {
            exceptions.Add(ex);
        }

        if (!HasCreatedApplication && hadFactories)
        {
            try
            {
                testContext.DisposeOwnedServiceProvider();
            }
            catch (Exception ex)
            {
                exceptions.Add(ex);
            }
        }

        DrnProgramHostRunner.ThrowIfAny(exceptions, "One or more errors occurred during ApplicationContext disposal.");
    }
}
