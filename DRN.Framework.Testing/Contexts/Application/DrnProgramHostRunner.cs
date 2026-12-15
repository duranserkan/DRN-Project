using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.DrnProgram.Configurators;
using DRN.Framework.Hosting.Extensions;
using DRN.Framework.Hosting.Utils.Vite;
using DRN.Framework.SharedKernel.Enums;
using DRN.Framework.Utils.Extensions;
using DRN.Framework.Utils.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Testing.Contexts.Application;

internal static class DrnProgramHostRunner<TProgram> where TProgram : DrnProgramBase<TProgram>, IDrnProgram, new()
{
    internal static bool IsDefaultEntryPoint => typeof(TProgram).Assembly.EntryPoint?.DeclaringType == typeof(TProgram);

    internal static async Task DiscoverServicesAsync(
        DrnTestContext testContext,
        string webRootPath,
        IConfiguration testConfiguration,
        List<Action<IConfigurationBuilder>> hostConfigs,
        List<Action<HostBuilderContext, IConfigurationBuilder>> appConfigs,
        List<Action<HostBuilderContext, IServiceCollection>> servicesConfigs,
        IDictionary<object, object> properties)
    {
        var services = await CollectServicesAsync(webRootPath, testConfiguration, hostConfigs, appConfigs, servicesConfigs, properties)
            .ConfigureAwait(false);
        testContext.ServiceCollection.Add(services);
    }

    private static async Task<IServiceCollection> CollectServicesAsync(
        string webRootPath,
        IConfiguration testConfiguration,
        List<Action<IConfigurationBuilder>> hostConfigs,
        List<Action<HostBuilderContext, IConfigurationBuilder>> appConfigs,
        List<Action<HostBuilderContext, IServiceCollection>> servicesConfigs,
        IDictionary<object, object> properties)
    {
        using var configuration = new ConfigurationManager();
        configuration.AddDrnSettings(typeof(TProgram).GetAssemblyName(), []);
        configuration.AddConfiguration(testConfiguration);
        foreach (var hostConfig in hostConfigs)
            hostConfig(configuration);

        var (hostContext, hostEnvironment, root) = DrnProgramHostRunner.CreateHostContext(
            typeof(TProgram).Assembly.GetName().Name ?? string.Empty, configuration, webRootPath, properties);
        List<IDisposable> ownedProviders = [];
        DrnProgramHostRunner.TrackDisposable(ownedProviders, hostEnvironment.ContentRootFileProvider);
        DrnProgramHostRunner.TrackDisposable(ownedProviders, hostEnvironment.WebRootFileProvider);

        IServiceCollection discovered;
        try
        {
            // Secondary programs bind app settings before registration. The native entry point replays callbacks at Build().
            if (!IsDefaultEntryPoint)
                foreach (var appConfig in appConfigs)
                    appConfig(hostContext, configuration);

            // An application configuration source must not turn discovery into a real startup.
            configuration.AddInMemoryCollection(new Dictionary<string, string?> { [ApplicationContextHelper.TemporaryApplicationKey] = "true" });
            using var settings = new AppSettings(configuration);
            var setup = await DrnProgramBase<TProgram>
                .CreateApplicationBuilder([], settings, new ScopedLog(settings), configureLogging: false)
                .ConfigureAwait(false);
            var builder = setup.Builder;
            DrnProgramHostRunner.TrackDisposable(ownedProviders, setup.InitialContentRootProvider);
            DrnProgramHostRunner.TrackDisposable(ownedProviders, setup.InitialWebRootProvider);
            DrnProgramHostRunner.TrackDisposable(ownedProviders, builder.Environment.ContentRootFileProvider);
            DrnProgramHostRunner.TrackDisposable(ownedProviders, builder.Environment.WebRootFileProvider);

            using (var builderConfiguration = builder.Configuration)
            {
                builderConfiguration.AddConfiguration(configuration);
                DrnNLogConfigurator.DisposeNLogProviders(builder.Services);
                builder.Logging.ClearProviders();

                _ = DrnProgramHostRunner.ConfigureWebRoot(builder, hostEnvironment, root);
                _ = DrnProgramHostRunner.ApplyContentRoot(builder, hostContext);

                if (IsDefaultEntryPoint)
                    foreach (var appConfig in appConfigs)
                        appConfig(hostContext, builderConfiguration);
                foreach (var configureServices in servicesConfigs)
                    configureServices(hostContext, builder.Services);

                discovered = builder.Services;
            }
        }
        catch (Exception discoveryException)
        {
            DrnProgramHostRunner.DisposeOnFailure(discoveryException, () => DrnProgramHostRunner.DisposeResources(ownedProviders));
            throw;
        }

        DrnProgramHostRunner.DisposeResources(ownedProviders);
        return discovered;
    }

    public static IHost BuildHost(
        DrnTestContext testContext,
        List<Action<IConfigurationBuilder>> hostConfigs,
        List<Action<HostBuilderContext, IConfigurationBuilder>> appConfigs,
        List<Action<HostBuilderContext, IServiceCollection>> servicesConfigs,
        List<Action<WebApplicationBuilder, HostBuilderContext>> containerConfigs,
        IDictionary<object, object> properties)
    {
        List<IDisposable> ownedResources = [];
        try
        {
            var configBuilder = new ConfigurationBuilder();
            configBuilder.AddDrnSettings(typeof(TProgram).GetAssemblyName(), []);
            var testConfiguration = testContext.BuildConfigurationRoot();
            DrnProgramHostRunner.TrackDisposable(ownedResources, testConfiguration);
            configBuilder.AddConfiguration(testConfiguration);

            foreach (var hostConfig in hostConfigs)
                hostConfig(configBuilder);

            var fallbackWebRootPath = ApplicationContextHelper.ResolveWebRootPath(typeof(TProgram));

            var initialConfiguration = configBuilder.Build();
            using var initialConfigurationOwner = initialConfiguration as IDisposable;
            var (hostContext, hostEnvironment, root) = DrnProgramHostRunner.CreateHostContext(
                typeof(TProgram).Assembly.GetName().Name ?? string.Empty, initialConfiguration, fallbackWebRootPath, properties);
            DrnProgramHostRunner.TrackDisposable(ownedResources, hostEnvironment.ContentRootFileProvider);
            DrnProgramHostRunner.TrackDisposable(ownedResources, hostEnvironment.WebRootFileProvider);

            foreach (var appConfig in appConfigs)
                appConfig(hostContext, configBuilder);

            var configuration = configBuilder.Build();
            DrnProgramHostRunner.TrackDisposable(ownedResources, configuration);
            var appSettings = new AppSettings(configuration);
            DrnProgramHostRunner.TrackDisposable(ownedResources, appSettings);

            var scopedLog = new ScopedLog(appSettings);
            var createApplication = () => DrnProgramBase<TProgram>.CreateApplicationAsync(
                args: [],
                appSettings: appSettings,
                scopeLog: scopedLog,
                configureBuilder: applicationBuilder =>
                {
                    var replacedWebRoot = DrnProgramHostRunner.ConfigureWebRoot(applicationBuilder, hostEnvironment, root);
                    DrnProgramHostRunner.TrackDisposable(ownedResources, replacedWebRoot);

                    var replacedContentRoot = DrnProgramHostRunner.ApplyContentRoot(applicationBuilder, hostContext);
                    DrnProgramHostRunner.TrackDisposable(ownedResources, replacedContentRoot);

                    applicationBuilder.Configuration.AddConfiguration(configuration);
                    applicationBuilder.WebHost.UseTestServer();

                    foreach (var configServices in servicesConfigs)
                        configServices(hostContext, applicationBuilder.Services);

                    foreach (var containerConfig in containerConfigs)
                        containerConfig(applicationBuilder, hostContext);
                });

            var application = ApplicationContext.RunSync(createApplication);

            return DrnProgramHostRunner.CreateOwnedHost(application, ownedResources);
        }
        catch (Exception hostException)
        {
            DrnProgramHostRunner.DisposeOnFailure(hostException, () => DrnProgramHostRunner.DisposeResources(ownedResources));
            throw;
        }
    }
}

internal static class DrnProgramHostRunner
{
    internal readonly record struct HostSetup(HostBuilderContext Context, IWebHostEnvironment Environment, WebRoot Root);
    internal readonly record struct WebRoot(string Path, bool Clear);

    internal static HostSetup CreateHostContext(
        string applicationName,
        IConfiguration configuration,
        string fallbackWebRootPath,
        IDictionary<object, object> properties)
    {
        var contentRoot = ResolveContentRootPath(configuration);
        var root = ResolveWebRootPath(configuration, contentRoot, fallbackWebRootPath);
        var environment = new HostEnvironment
        {
            ApplicationName = applicationName,
            EnvironmentName = configuration["Environment"] ?? nameof(AppEnvironment.Development),
            ContentRootPath = contentRoot,
            ContentRootFileProvider = CreateFileProvider(contentRoot),
            WebRootPath = root.Path,
            WebRootFileProvider = CreateFileProvider(root.Path)
        };
        var hostContext = new HostBuilderContext(properties)
        {
            Configuration = configuration,
            HostingEnvironment = environment
        };
        // ASP.NET Core otherwise initializes a second environment and creates missing web roots on disk.
        if (root.Clear || (root.Path.Length > 0 && environment.WebRootFileProvider is NullFileProvider))
            properties[typeof(WebHostBuilderContext)] = new WebHostBuilderContext
            {
                HostingEnvironment = environment,
                Configuration = configuration
            };
        return new(hostContext, environment, root);
    }

    private static string ResolveContentRootPath(IConfiguration configuration)
    {
        var configuredRoot = configuration[HostDefaults.ContentRootKey];
        return string.IsNullOrEmpty(configuredRoot) ? AppContext.BaseDirectory : Path.GetFullPath(configuredRoot);
    }

    private static WebRoot ResolveWebRootPath(
        IConfiguration configuration,
        string contentRoot,
        string fallbackWebRootPath)
    {
        var configuredWebRoot = configuration[WebHostDefaults.WebRootKey];
        if (configuredWebRoot is null)
            return new(fallbackWebRootPath, false);

        if (string.IsNullOrWhiteSpace(configuredWebRoot))
            return new(string.Empty, true);

        var resolved = Path.IsPathRooted(configuredWebRoot)
            ? Path.GetFullPath(configuredWebRoot)
            : Path.GetFullPath(configuredWebRoot, contentRoot);
        return new(resolved, false);
    }

    private static IFileProvider CreateFileProvider(string path) =>
        !string.IsNullOrEmpty(path) && Directory.Exists(path)
            ? new PhysicalFileProvider(path)
            : new NullFileProvider();

    internal static IDisposable? ApplyContentRoot(WebApplicationBuilder builder, HostBuilderContext hostContext)
    {
        var previousProvider = builder.Environment.ContentRootFileProvider;
        var nextProvider = hostContext.HostingEnvironment.ContentRootFileProvider;
        builder.Environment.ContentRootPath = hostContext.HostingEnvironment.ContentRootPath;
        builder.Environment.ContentRootFileProvider = nextProvider;
        builder.WebHost.UseContentRoot(builder.Environment.ContentRootPath);
        hostContext.HostingEnvironment = builder.Environment;
        hostContext.Configuration = builder.Configuration;
        if (hostContext.Properties.TryGetValue(typeof(WebHostBuilderContext), out var cached) &&
            cached is WebHostBuilderContext webContext)
        {
            webContext.HostingEnvironment = builder.Environment;
            // GenericWebHostBuilder expects the bootstrap host's web options alongside its context.
            foreach (var property in builder.Host.Properties)
                hostContext.Properties.TryAdd(property.Key, property.Value);
        }
        return ReferenceEquals(previousProvider, nextProvider) ? null : previousProvider as IDisposable;
    }

    internal static IDisposable? ConfigureWebRoot(
        WebApplicationBuilder builder,
        IWebHostEnvironment hostEnvironment,
        WebRoot root)
    {
        var webRootPath = root.Path;
        if (string.IsNullOrEmpty(webRootPath))
        {
            builder.Services.Replace(ServiceDescriptor.Singleton<IViteManifest, EmptyViteManifest>());
            if (!root.Clear)
                return null;

            var clearedProvider = builder.Environment.WebRootFileProvider;
            builder.Environment.WebRootPath = string.Empty;
            builder.Environment.WebRootFileProvider = hostEnvironment.WebRootFileProvider;
            return clearedProvider as IDisposable;
        }

        var previousProvider = builder.Environment.WebRootFileProvider;
        var nextProvider = hostEnvironment.WebRootFileProvider;
        builder.Environment.WebRootPath = webRootPath;
        builder.Environment.WebRootFileProvider = nextProvider;
        builder.WebHost.UseWebRoot(webRootPath);
        return ReferenceEquals(previousProvider, nextProvider) ? null : previousProvider as IDisposable;
    }

    internal static void TrackDisposable(List<IDisposable> resources, object? candidate)
    {
        if (candidate is not IDisposable disposable)
            return;

        foreach (var existing in resources)
            if (ReferenceEquals(existing, disposable))
                return;

        resources.Add(disposable);
    }

    internal static void DisposeResources(IReadOnlyList<IDisposable> resources)
    {
        List<Exception> exceptions = [];
        for (var i = resources.Count - 1; i >= 0; i--)
        {
            try
            {
                resources[i].Dispose();
            }
            catch (Exception exception)
            {
                exceptions.Add(exception);
            }
        }

        ThrowIfAny(exceptions);
    }

    internal static void DisposeOnFailure(Exception primaryException, Action dispose)
    {
        try
        {
            dispose();
        }
        catch (Exception disposalException)
        {
            throw new AggregateException(primaryException, disposalException);
        }
    }

    internal static void ThrowIfAny(List<Exception> exceptions, string? aggregateMessage = null)
    {
        if (exceptions.Count == 1)
            ExceptionDispatchInfo.Capture(exceptions[0]).Throw();

        if (exceptions.Count > 1)
            throw aggregateMessage is null
                ? new AggregateException(exceptions)
                : new AggregateException(aggregateMessage, exceptions);
    }

    internal static IHost CreateOwnedHost(IHost host, IReadOnlyList<IDisposable> ownedResources) =>
        new AppSettingsOwnedHost(host, ownedResources);

    private sealed class AppSettingsOwnedHost(IHost host, IReadOnlyList<IDisposable> ownedResources) : IHost
    {
        private readonly bool[] _disposedResources = new bool[ownedResources.Count];
        private bool _hostDisposed;

        public IServiceProvider Services => host.Services;

        public Task StartAsync(CancellationToken cancellationToken = default) => host.StartAsync(cancellationToken);

        public Task StopAsync(CancellationToken cancellationToken = default) => host.StopAsync(cancellationToken);

        [SuppressMessage("SonarQube", "S3877", Justification = "Intentionally preserves host and settings disposal failures so test teardown errors remain observable.")]
        public void Dispose()
        {
            List<Exception> exceptions = [];

            if (!_hostDisposed)
            {
                try
                {
                    host.Dispose();
                    _hostDisposed = true;
                }
                catch (Exception exception)
                {
                    exceptions.Add(exception);
                }
            }

            for (var i = ownedResources.Count - 1; i >= 0; i--)
            {
                if (_disposedResources[i])
                    continue;

                try
                {
                    ownedResources[i].Dispose();
                    _disposedResources[i] = true;
                }
                catch (Exception exception)
                {
                    exceptions.Add(exception);
                }
            }

            ThrowIfAny(exceptions);
        }
    }

    private sealed class HostEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = string.Empty;
        public string ApplicationName { get; set; } = string.Empty;
        public string WebRootPath { get; set; } = string.Empty;
        public required IFileProvider WebRootFileProvider { get; set; }
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public required IFileProvider ContentRootFileProvider { get; set; }
    }
}
