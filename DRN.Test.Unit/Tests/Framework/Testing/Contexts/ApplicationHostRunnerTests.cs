using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Utils.Vite;
using DRN.Framework.Testing.Contexts.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using NLog;
using NLog.Config;
using NLog.Extensions.Logging;
using NLog.Web;

namespace DRN.Test.Unit.Tests.Framework.Testing.Contexts;

public class ApplicationHostRunnerTests
{
    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Discovery_Should_Dispose_Replaced_Providers_And_Preserve_Shared_NLog(bool failServicesConfig)
    {
        using var testContext = CreateTestContext(nameof(Discovery_Should_Dispose_Replaced_Providers_And_Preserve_Shared_NLog));
        var contentRoot = Path.Combine(testContext.GetTempPath(), "content-root");
        var webRoot = Path.Combine(testContext.GetTempPath(), "web-root");
        Directory.CreateDirectory(contentRoot);
        Directory.CreateDirectory(webRoot);

        var contentProvider = new TrackingFileProvider();
        var webProvider = new TrackingFileProvider();
        using var nlogFactory = new LogFactory { Configuration = new LoggingConfiguration() };
        using var sharedProvider = new NLogLoggerProvider(new NLogAspNetCoreOptions { ShutdownOnDispose = true }, nlogFactory);
        var state = new DiscoveryProbeState
        {
            ContentRootProvider = contentProvider,
            WebRootProvider = webProvider,
            SharedProvider = sharedProvider
        };
        DiscoveryProbeProgram.CurrentState.Value = state;
        try
        {
            var testConfiguration = testContext.BuildConfigurationRoot();
            using var testConfigurationOwner = testConfiguration as IDisposable;
            List<Action<IConfigurationBuilder>> hostConfigs =
            [
                config => config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [HostDefaults.ContentRootKey] = contentRoot,
                    [WebHostDefaults.WebRootKey] = webRoot
                })
            ];
            List<Action<HostBuilderContext, IServiceCollection>> servicesConfigs = failServicesConfig
                ? [(_, _) => throw new InvalidOperationException("Discovery failure.")]
                : [];

            Func<Task> discover = () => DrnProgramHostRunner<DiscoveryProbeProgram>.DiscoverServicesAsync(
                testContext,
                webRootPath: string.Empty,
                testConfiguration,
                hostConfigs,
                [],
                servicesConfigs,
                new Dictionary<object, object>());

            if (failServicesConfig)
            {
                await discover.Should().ThrowExactlyAsync<InvalidOperationException>().WithMessage("Discovery failure.");
            }
            else
            {
                await discover.Should().NotThrowAsync();
                testContext.ServiceCollection.Where(descriptor => descriptor.ServiceType == typeof(ILoggerProvider)).Should().BeEmpty();
            }

            contentProvider.DisposeCount.Should().Be(1);
            webProvider.DisposeCount.Should().Be(1);
            nlogFactory.Configuration.Should().NotBeNull();
        }
        finally
        {
            DiscoveryProbeProgram.CurrentState.Value = null;
        }
    }

    [Fact]
    public async Task Failed_Discovery_Cleanup_Should_Preserve_Only_Previous_Registrations()
    {
        using var context = CreateTestContext(nameof(Failed_Discovery_Cleanup_Should_Preserve_Only_Previous_Registrations));
        context.ServiceCollection.AddSingleton(new AsyncMarker("previous"));
        var previous = context.ServiceCollection.ToArray();
        var configuration = context.BuildConfigurationRoot();
        using var configurationOwner = configuration as IDisposable;
        DiscoveryProbeProgram.CurrentState.Value = new DiscoveryProbeState
        {
            WebRootProvider = new TrackingFileProvider { FailDisposal = true }
        };
        try
        {
            Func<Task> discover = () => DrnProgramHostRunner<DiscoveryProbeProgram>.DiscoverServicesAsync(
                context, string.Empty, configuration, [], [],
                [(_, services) => services.AddSingleton(new AsyncMarker("failed"))], new Dictionary<object, object>());
            await discover.Should().ThrowExactlyAsync<InvalidOperationException>().WithMessage("Provider cleanup failed.");
            context.ServiceCollection.Should().Equal(previous);
        }
        finally
        {
            DiscoveryProbeProgram.CurrentState.Value = null;
        }
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public void BuildHost_Should_Dispose_AppSettings_And_File_Providers_On_Host_Dispose_And_Failure(bool failBuild)
    {
        using var testContext = CreateTestContext(nameof(BuildHost_Should_Dispose_AppSettings_And_File_Providers_On_Host_Dispose_And_Failure));
        var contentRoot = Path.Combine(testContext.GetTempPath(), "content");
        var webRoot = Path.Combine(testContext.GetTempPath(), "wwwroot");
        Directory.CreateDirectory(contentRoot);
        Directory.CreateDirectory(webRoot);

        var contentProvider = new TrackingFileProvider();
        var webProvider = new TrackingFileProvider();
        var state = new DiscoveryProbeState
        {
            ContentRootProvider = contentProvider,
            WebRootProvider = webProvider
        };
        DiscoveryProbeProgram.CurrentState.Value = state;
        try
        {
            List<Action<IConfigurationBuilder>> hostConfigs =
            [
                config => config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [HostDefaults.ContentRootKey] = contentRoot,
                    [WebHostDefaults.WebRootKey] = webRoot
                })
            ];
            List<Action<HostBuilderContext, IServiceCollection>> servicesConfigs = failBuild
                ? [(_, _) => throw new InvalidOperationException("Secondary host build failure.")]
                : [];

            if (failBuild)
            {
                Action build = () => _ = DrnProgramHostRunner<DiscoveryProbeProgram>.BuildHost(
                    testContext, hostConfigs, [], servicesConfigs, [], new Dictionary<object, object>());
                build.Should().ThrowExactly<InvalidOperationException>().WithMessage("Secondary host build failure.");
            }
            else
            {
                var host = DrnProgramHostRunner<DiscoveryProbeProgram>.BuildHost(
                    testContext, hostConfigs, [], servicesConfigs, [], new Dictionary<object, object>());
                state.CapturedAppSettings.Should().NotBeNull();
                var liveKey = state.CapturedAppSettings!.NexusAppSettings.GetDefaultKey();

                contentProvider.DisposeCount.Should().Be(0);
                webProvider.DisposeCount.Should().Be(0);
                liveKey.MacKey.Bytes.Length.Should().BeGreaterThan(0);

                host.Dispose();
                host.Dispose();
            }

            contentProvider.DisposeCount.Should().Be(1);
            webProvider.DisposeCount.Should().Be(1);
            state.CapturedAppSettings.Should().NotBeNull();
            var defaultKey = state.CapturedAppSettings!.NexusAppSettings.GetDefaultKey();
            Action readDisposedKey = () => _ = defaultKey.MacKey.Bytes;
            readDisposedKey.Should().Throw<ObjectDisposedException>();
        }
        finally
        {
            DiscoveryProbeProgram.CurrentState.Value = null;
        }
    }

    [Fact]
    public async Task DiscoverServicesAsync_And_BuildHost_Should_Honor_Relative_Missing_And_Empty_WebRoot_Overrides()
    {
        using var testContext = CreateTestContext(nameof(DiscoverServicesAsync_And_BuildHost_Should_Honor_Relative_Missing_And_Empty_WebRoot_Overrides));
        var contentRoot = Path.Combine(testContext.GetTempPath(), "app-root");
        var relativeWebRoot = Path.Combine(contentRoot, "static-files");
        Directory.CreateDirectory(relativeWebRoot);
        var assetPath = Path.Combine(relativeWebRoot, "probe.txt");
        await File.WriteAllTextAsync(assetPath, "probe");

        var testConfiguration = testContext.BuildConfigurationRoot();
        using var testConfigurationOwner = testConfiguration as IDisposable;

        // 1. Relative WebRootKey resolves against content root.
        string? observedDiscoveryWebRootPath = null;
        var observedDiscoveryFileExists = false;
        await DrnProgramHostRunner<DiscoveryProbeProgram>.DiscoverServicesAsync(
            testContext,
            webRootPath: string.Empty,
            testConfiguration,
            [config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [HostDefaults.ContentRootKey] = contentRoot,
                [WebHostDefaults.WebRootKey] = "static-files"
            })],
            [],
            [(hostContext, _) =>
            {
                var webEnv = (IWebHostEnvironment)hostContext.HostingEnvironment;
                observedDiscoveryWebRootPath = webEnv.WebRootPath;
                observedDiscoveryFileExists = webEnv.WebRootFileProvider.GetFileInfo("probe.txt").Exists;
            }],
            new Dictionary<object, object>());

        observedDiscoveryWebRootPath.Should().Be(relativeWebRoot);
        observedDiscoveryFileExists.Should().BeTrue();

        using (var host = BuildHostWithRoots(testContext, contentRoot, "static-files"))
        {
            var env = host.Services.GetRequiredService<IWebHostEnvironment>();
            env.WebRootPath.Should().Be(relativeWebRoot);
            env.WebRootFileProvider.GetFileInfo("probe.txt").Exists.Should().BeTrue();
        }

        // 2. Missing WebRoot directory falls back to NullFileProvider without throwing DirectoryNotFoundException.
        var missingWebRoot = Path.Combine(contentRoot, "missing-wwwroot");
        using (var host = BuildHostWithRoots(testContext, contentRoot, missingWebRoot))
        {
            var env = host.Services.GetRequiredService<IWebHostEnvironment>();
            env.WebRootPath.Should().Be(missingWebRoot);
            env.WebRootFileProvider.Should().BeOfType<NullFileProvider>();
        }

        // 3. Explicit empty WebRootKey clears web root and registers EmptyViteManifest.
        using (var host = BuildHostWithRoots(testContext, contentRoot, string.Empty))
        {
            var env = host.Services.GetRequiredService<IWebHostEnvironment>();
            env.WebRootPath.Should().BeEmpty();
            env.WebRootFileProvider.Should().BeOfType<NullFileProvider>();
            host.Services.GetRequiredService<IViteManifest>().Should().BeOfType<EmptyViteManifest>();
        }
    }

    [Fact]
    public async Task RunSync_And_BuildHost_Should_Not_Deadlock_On_Async_AddServicesAsync_Under_SynchronizationContext()
    {
        using var testContext = CreateTestContext(nameof(RunSync_And_BuildHost_Should_Not_Deadlock_On_Async_AddServicesAsync_Under_SynchronizationContext));
        var testConfiguration = testContext.BuildConfigurationRoot();
        using var testConfigurationOwner = testConfiguration as IDisposable;

        await RunOnNonPumpingSynchronizationContextAsync(() =>
        {
            ApplicationContext.RunSync(() => DrnProgramHostRunner<AsyncServicesProgram>.DiscoverServicesAsync(
                testContext,
                webRootPath: string.Empty,
                testConfiguration,
                [],
                [],
                [],
                new Dictionary<object, object>()));

            testContext.ServiceCollection.Should().Contain(descriptor => descriptor.ServiceType == typeof(AsyncMarker));

            using var host = DrnProgramHostRunner<AsyncServicesProgram>.BuildHost(
                testContext, [], [], [], [], new Dictionary<object, object>());

            host.Services.GetRequiredService<AsyncMarker>().Value.Should().Be("discovered");
        });
    }

    private static DrnTestContext CreateTestContext(string methodName)
    {
        var method = typeof(ApplicationHostRunnerTests).GetMethod(methodName)!;
        return new DrnTestContext(method, triggerStartUp: false);
    }

    private static IHost BuildHostWithRoots(DrnTestContext testContext, string contentRoot, string webRoot) =>
        DrnProgramHostRunner<DiscoveryProbeProgram>.BuildHost(
            testContext,
            [config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [HostDefaults.ContentRootKey] = contentRoot,
                [WebHostDefaults.WebRootKey] = webRoot
            })],
            [],
            [],
            [],
            new Dictionary<object, object>());

    private static async Task RunOnNonPumpingSynchronizationContextAsync(Action work)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new NonPumpingSynchronizationContext());
            try
            {
                work();
                completed.TrySetResult();
            }
            catch (Exception exception)
            {
                completed.TrySetException(exception);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(null);
            }
        })
        {
            IsBackground = true
        };

        thread.Start();
        try
        {
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }
    }

    private sealed class NonPumpingSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
        }
    }

    private sealed class TrackingFileProvider : IFileProvider, IDisposable
    {
        private readonly NullFileProvider _inner = new();

        public int DisposeCount { get; private set; }
        public bool FailDisposal { get; init; }

        public IDirectoryContents GetDirectoryContents(string subpath) => _inner.GetDirectoryContents(subpath);

        public IFileInfo GetFileInfo(string subpath) => _inner.GetFileInfo(subpath);

        public IChangeToken Watch(string filter) => _inner.Watch(filter);

        public void Dispose()
        {
            DisposeCount++;
            if (FailDisposal) throw new InvalidOperationException("Provider cleanup failed.");
        }
    }

    private sealed class DiscoveryProbeState
    {
        public TrackingFileProvider? ContentRootProvider { get; init; }
        public TrackingFileProvider? WebRootProvider { get; init; }
        public NLogLoggerProvider? SharedProvider { get; init; }
        public IAppSettings? CapturedAppSettings { get; set; }
    }

    private sealed class DiscoveryProbeProgram : DrnProgramBase<DiscoveryProbeProgram>, IDrnProgram
    {
        public static readonly AsyncLocal<DiscoveryProbeState?> CurrentState = new();

        public static Task Main(string[] args) => Task.CompletedTask;

        protected override void ConfigureApplicationBuilder(WebApplicationBuilder applicationBuilder, IAppSettings appSettings)
        {
            applicationBuilder.Logging.ClearProviders();
            ConfigureWebHostBuilder(appSettings, applicationBuilder.WebHost);

            var state = CurrentState.Value;
            if (state?.ContentRootProvider is not null)
            {
                (applicationBuilder.Environment.ContentRootFileProvider as IDisposable)?.Dispose();
                applicationBuilder.Environment.ContentRootFileProvider = state.ContentRootProvider;
            }

            if (state?.WebRootProvider is not null)
            {
                (applicationBuilder.Environment.WebRootFileProvider as IDisposable)?.Dispose();
                applicationBuilder.Environment.WebRootFileProvider = state.WebRootProvider;
            }

            if (state?.SharedProvider is not null)
                applicationBuilder.Logging.AddProvider(state.SharedProvider);
        }

        protected override void ConfigureApplication(WebApplication application, IAppSettings appSettings)
        {
        }

        protected override void ValidateEndpoints(WebApplication application, IAppSettings appSettings)
        {
        }

        protected override Task ValidateServicesAsync(WebApplication application, IScopedLog scopeLog) => Task.CompletedTask;

        protected override Task AddServicesAsync(WebApplicationBuilder builder, IAppSettings appSettings, IScopedLog scopedLog)
        {
            if (CurrentState.Value is { } state)
                state.CapturedAppSettings = appSettings;

            return Task.CompletedTask;
        }
    }

    private sealed record AsyncMarker(string Value);

    private sealed class AsyncServicesProgram : DrnProgramBase<AsyncServicesProgram>, IDrnProgram
    {
        public static Task Main(string[] args) => Task.CompletedTask;

        protected override void ConfigureApplicationBuilder(WebApplicationBuilder applicationBuilder, IAppSettings appSettings)
        {
            applicationBuilder.Logging.ClearProviders();
            ConfigureWebHostBuilder(appSettings, applicationBuilder.WebHost);
        }

        protected override void ConfigureApplication(WebApplication application, IAppSettings appSettings)
        {
        }

        protected override void ValidateEndpoints(WebApplication application, IAppSettings appSettings)
        {
        }

        protected override Task ValidateServicesAsync(WebApplication application, IScopedLog scopeLog) => Task.CompletedTask;

        protected override async Task AddServicesAsync(WebApplicationBuilder builder, IAppSettings appSettings, IScopedLog scopedLog)
        {
            await Task.Delay(5);
            builder.Services.AddSingleton(new AsyncMarker("discovered"));
        }
    }
}
