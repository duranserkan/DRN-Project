using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using DRN.Framework.Hosting.DrnProgram;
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
    internal static readonly string TemporaryApplicationKey = DrnDevelopmentSettings.GetKey(nameof(DrnDevelopmentSettings.TemporaryApplication));

    internal static async Task DiscoverServicesAsync(
        DrnTestContext testContext,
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

        var hostContext = CreateHostContext(configuration, webRootPath, properties);
        using var contentRootProvider = hostContext.HostingEnvironment.ContentRootFileProvider as IDisposable;
        // Secondary programs bind app settings before registration. The native entry point replays callbacks at Build().
        if (!IsDefaultEntryPoint)
            foreach (var appConfig in appConfigs)
                appConfig(hostContext, configuration);

        // An application configuration source must not turn discovery into a real startup.
        configuration.AddInMemoryCollection(new Dictionary<string, string?> { [TemporaryApplicationKey] = "true" });
        using var settings = new AppSettings(configuration);
        var (_, builder) = await DrnProgramBase<TProgram>.CreateApplicationBuilder([], settings, new ScopedLog(settings));
        using var builderConfiguration = builder.Configuration;
        builderConfiguration.AddConfiguration(configuration);
        builder.Logging.ClearProviders();
        using var webRootProvider = ConfigureWebRoot(builder, webRootPath);
        ApplyContentRoot(builder, hostContext);
        if (IsDefaultEntryPoint)
            foreach (var appConfig in appConfigs)
                appConfig(hostContext, builderConfiguration);
        foreach (var configureServices in servicesConfigs)
            configureServices(hostContext, builder.Services);

        testContext.ServiceCollection.Add(builder.Services);
    }

    private static HostBuilderContext CreateHostContext(IConfiguration configuration, string webRootPath, IDictionary<object, object> properties)
    {
        var configuredRoot = configuration[HostDefaults.ContentRootKey];
        var contentRoot = string.IsNullOrEmpty(configuredRoot) ? AppContext.BaseDirectory : Path.GetFullPath(configuredRoot);
        return new HostBuilderContext(properties)
        {
            Configuration = configuration,
            HostingEnvironment = new HostEnvironment
            {
                ApplicationName = typeof(TProgram).Assembly.GetName().Name ?? string.Empty,
                EnvironmentName = configuration["Environment"] ?? nameof(AppEnvironment.Development),
                ContentRootPath = contentRoot,
                ContentRootFileProvider = Directory.Exists(contentRoot) ? new PhysicalFileProvider(contentRoot) : new NullFileProvider(),
                WebRootPath = webRootPath
            }
        };
    }

    private static void ApplyContentRoot(WebApplicationBuilder builder, HostBuilderContext hostContext)
    {
        builder.Environment.ContentRootPath = hostContext.HostingEnvironment.ContentRootPath;
        builder.Environment.ContentRootFileProvider = hostContext.HostingEnvironment.ContentRootFileProvider;
        builder.WebHost.UseContentRoot(builder.Environment.ContentRootPath);
        hostContext.HostingEnvironment = builder.Environment;
        hostContext.Configuration = builder.Configuration;
    }

    private static PhysicalFileProvider? ConfigureWebRoot(WebApplicationBuilder builder, string webRootPath)
    {
        if (string.IsNullOrEmpty(webRootPath))
        {
            builder.Services.AddSingleton<IViteManifest, EmptyViteManifest>();
            return null;
        }

        var provider = new PhysicalFileProvider(webRootPath);
        builder.Environment.WebRootPath = webRootPath;
        builder.Environment.WebRootFileProvider = provider;
        builder.WebHost.UseWebRoot(webRootPath);
        return provider;
    }

    public static IHost BuildHost(
        DrnTestContext testContext,
        List<Action<IConfigurationBuilder>> hostConfigs,
        List<Action<HostBuilderContext, IConfigurationBuilder>> appConfigs,
        List<Action<HostBuilderContext, IServiceCollection>> servicesConfigs,
        List<Action<WebApplicationBuilder, HostBuilderContext>> containerConfigs,
        IDictionary<object, object> properties)
    {
        var configBuilder = new ConfigurationBuilder();
        configBuilder.AddDrnSettings(typeof(TProgram).GetAssemblyName(), []);
        configBuilder.AddConfiguration(testContext.BuildConfigurationRoot());

        foreach (var hostConfig in hostConfigs)
            hostConfig(configBuilder);

        var webRootPath = ApplicationContextHelper.ResolveWebRootPath(typeof(TProgram));

        var initialConfiguration = configBuilder.Build();
        var hostContext = CreateHostContext(initialConfiguration, webRootPath, properties);

        foreach (var appConfig in appConfigs)
            appConfig(hostContext, configBuilder);

        var configuration = configBuilder.Build();
        var appSettings = new AppSettings(configuration);

        try
        {
            var scopedLog = new ScopedLog(appSettings);
            var application = DrnProgramBase<TProgram>.CreateApplicationAsync(
                args: [],
                appSettings: appSettings,
                scopeLog: scopedLog,
                configureBuilder: applicationBuilder =>
                {
                    ConfigureWebRoot(applicationBuilder, webRootPath);

                    ApplyContentRoot(applicationBuilder, hostContext);

                    applicationBuilder.Configuration.AddConfiguration(configuration);
                    applicationBuilder.WebHost.UseTestServer();

                    foreach (var configServices in servicesConfigs)
                        configServices(hostContext, applicationBuilder.Services);

                    foreach (var containerConfig in containerConfigs)
                        containerConfig(applicationBuilder, hostContext);
                }).GetAwaiter().GetResult();

            return new AppSettingsOwnedHost(application, appSettings);
        }
        catch (Exception hostException)
        {
            try
            {
                appSettings.Dispose();
            }
            catch (Exception disposalException)
            {
                throw new AggregateException(hostException, disposalException);
            }

            throw;
        }
    }

    private sealed class AppSettingsOwnedHost(IHost host, AppSettings appSettings) : IHost
    {
        private bool _hostDisposed;
        private bool _appSettingsDisposed;

        public IServiceProvider Services => host.Services;

        public Task StartAsync(CancellationToken cancellationToken = default) => host.StartAsync(cancellationToken);

        public Task StopAsync(CancellationToken cancellationToken = default) => host.StopAsync(cancellationToken);

        [SuppressMessage("SonarQube", "S3877", Justification = "Intentionally preserves host and settings disposal failures so test teardown errors remain observable.")]
        public void Dispose()
        {
            Exception? hostException = null;
            Exception? appSettingsException = null;

            if (!_hostDisposed)
            {
                try
                {
                    host.Dispose();
                    _hostDisposed = true;
                }
                catch (Exception exception)
                {
                    hostException = exception;
                }
            }

            if (!_appSettingsDisposed)
            {
                try
                {
                    appSettings.Dispose();
                    _appSettingsDisposed = true;
                }
                catch (Exception exception)
                {
                    appSettingsException = exception;
                }
            }

            if (hostException is not null && appSettingsException is not null)
                throw new AggregateException(hostException, appSettingsException);

            if (hostException is not null)
                ExceptionDispatchInfo.Capture(hostException).Throw();

            if (appSettingsException is not null)
                ExceptionDispatchInfo.Capture(appSettingsException).Throw();
        }
    }

    private sealed class HostEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = string.Empty;
        public string ApplicationName { get; set; } = string.Empty;
        public string WebRootPath { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
