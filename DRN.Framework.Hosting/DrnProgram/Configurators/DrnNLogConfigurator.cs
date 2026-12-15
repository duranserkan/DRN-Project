using Microsoft.Extensions.Logging;
using NLog;
using NLog.Extensions.Logging;
using NLog.Web;

namespace DRN.Framework.Hosting.DrnProgram.Configurators;

internal static class DrnNLogConfigurator
{
    internal static NLogAspNetCoreOptions CreateDefaultOptions() => new()
    {
        ReplaceLoggerFactory = false,
        RemoveLoggerFactoryFilter = false,
        ShutdownOnDispose = true
    };

    internal static LogFactory CreateLogFactory(IAppSettings appSettings, string configSectionName)
    {
        var logFactory = new LogFactory();
        try
        {
            logFactory.Setup().SetupExtensions(ext =>
            {
                ext.RegisterAssembly("NLog.Extensions.Logging");
                ext.RegisterAssembly("NLog.Web.AspNetCore");
                ext.RegisterAssembly("NLog.Targets.Network");
            });

            logFactory.Configuration = new NLogLoggingConfiguration(appSettings.GetRequiredSection(configSectionName));
            return logFactory;
        }
        catch
        {
            logFactory.Dispose();
            throw;
        }
    }

    internal static void ConfigureLoggingBuilder(
        IAppSettings appSettings,
        ILoggingBuilder loggingBuilder,
        string configSectionName,
        NLogAspNetCoreOptions options)
    {
        if (appSettings.TryGetSection("Logging", out var loggingSection))
            loggingBuilder.AddConfiguration(loggingSection);

        loggingBuilder.ClearProviders();
        if (appSettings.TryGetSection(configSectionName, out _))
        {
            // Build can fail after the provider factory ran but before the host took ownership.
            var registration = new HostLogging(appSettings, configSectionName);
            loggingBuilder.Services.AddSingleton(registration);
            loggingBuilder.AddNLogWeb(options, _ => registration.Create());
        }
    }

    private sealed class HostLogging(IAppSettings settings, string section)
    {
        internal LogFactory? Factory { get; private set; }
        internal LogFactory Create() => Factory = CreateLogFactory(settings, section);
    }

    internal static void DisposeNLogProviders(IServiceCollection services)
    {
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var descriptor = services[i];
            if (descriptor.IsKeyedService) continue;
            if (descriptor.ImplementationInstance is HostLogging registration)
                registration.Factory?.Dispose();
            // Instance registrations retain their external owner, including isolated factories.
            else if (!services.IsReadOnly && descriptor.ServiceType == typeof(ILoggerProvider) &&
                     descriptor.ImplementationInstance is NLogLoggerProvider)
                services.RemoveAt(i);
        }
    }
}
