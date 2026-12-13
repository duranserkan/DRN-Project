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

        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [DrnDevelopmentSettings.GetKey(nameof(DrnDevelopmentSettings.TemporaryApplication))] = "true"
        });
        using var settings = new AppSettings(configuration);
        var (_, builder) = await DrnProgramBase<TProgram>.CreateApplicationBuilder([], settings, new ScopedLog(settings));
        using var builderConfiguration = builder.Configuration;
        builderConfiguration.AddConfiguration(configuration);
        builder.Logging.ClearProviders();
        using var webRootProvider = ConfigureWebRoot(builder, webRootPath);
        var contentRoot = ResolveContentRoot(configuration);
        using var contentRootProvider = Directory.Exists(contentRoot) ? new PhysicalFileProvider(contentRoot) : null;
        builder.Environment.ContentRootPath = contentRoot;
        builder.Environment.ContentRootFileProvider = (IFileProvider?)contentRootProvider ?? new NullFileProvider();

        var hostContext = new HostBuilderContext(properties)
        {
            Configuration = builderConfiguration,
            HostingEnvironment = builder.Environment
        };
        foreach (var appConfig in appConfigs)
            appConfig(hostContext, builderConfiguration);
        foreach (var configureServices in servicesConfigs)
            configureServices(hostContext, builder.Services);

        testContext.ServiceCollection.Add(builder.Services);
    }

    private static string ResolveContentRoot(IConfiguration configuration)
    {
        var configuredRoot = configuration[HostDefaults.ContentRootKey];
        return string.IsNullOrEmpty(configuredRoot) ? AppContext.BaseDirectory : Path.GetFullPath(configuredRoot);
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
        var contentRootPath = ResolveContentRoot(initialConfiguration);

        var contentRootFileProvider = Directory.Exists(contentRootPath)
            ? (IFileProvider)new PhysicalFileProvider(contentRootPath)
            : new NullFileProvider();

        var hostContext = new HostBuilderContext(properties)
        {
            Configuration = initialConfiguration,
            HostingEnvironment = new HostEnvironment
            {
                ApplicationName = typeof(TProgram).Assembly.GetName().Name ?? string.Empty,
                EnvironmentName = initialConfiguration["Environment"] ?? nameof(AppEnvironment.Development),
                ContentRootPath = contentRootPath,
                ContentRootFileProvider = contentRootFileProvider,
                WebRootPath = webRootPath
            }
        };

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

                    applicationBuilder.Environment.ContentRootPath = contentRootPath;
                    applicationBuilder.Environment.ContentRootFileProvider = contentRootFileProvider;
                    applicationBuilder.WebHost.UseContentRoot(contentRootPath);

                    hostContext.HostingEnvironment = applicationBuilder.Environment;
                    hostContext.Configuration = applicationBuilder.Configuration;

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
