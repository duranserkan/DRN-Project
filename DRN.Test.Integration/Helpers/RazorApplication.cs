using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.Json;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Utils.Vite;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Testing.Contexts.Mailpit;
using DRN.Framework.Testing.Contexts.Postgres;
using DRN.Nexus.Hosted;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration.Memory;
using Sample.Hosted.Settings;
using Sample.Infra.Databases.DrnDataProtection;

namespace DRN.Test.Integration.Helpers;

internal static class RazorApplication
{
    private const string Address = "http://127.0.0.1:0";

    internal static async Task<WebApplicationFactory<TProgram>> StartAsync<TProgram>(DrnTestContext context,
        string environment, CancellationToken token, string? connectionString = null, MailpitInbox? inbox = null,
        MfaTestClock? clock = null, string? initialAdmin = null, bool laxApplicationCookie = false)
        where TProgram : DrnProgramBase<TProgram>, IDrnProgram, new()
    {
        var nexus = typeof(TProgram) == typeof(NexusProgram);
        var appId = nexus ? 126 : 0;
        var root = ContentRoot(typeof(TProgram).Assembly, inbox != null);
        Configure(context, root, environment, appId);
        // Reapply the private transport after the site's settings so a deployment default cannot win.
        if (inbox != null)
            context.AddToConfiguration(new MemoryConfigurationSource { InitialData = inbox.SmtpConfiguration() });
        if (!nexus) context.AddToConfiguration("Identity:InitialSystemAdminEmail", initialAdmin ?? "");
        var app = context.ApplicationContext.CreateApplication<TProgram>(builder =>
            builder.ConfigureServices(services =>
            {
                // Non-development SMTP disallows a local plaintext inbox. Discovery sends no messages.
                if (inbox == null) PageTestHelper.AddStubEmailTransport(services);
                if (laxApplicationCookie)
                    services.ConfigureApplicationCookie(options => options.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax);
                // Protect the disposable Nexus key ring without installing a machine certificate.
                if (nexus)
                    services.AddOptions<KeyManagementOptions>().Configure<IServiceProvider>((keys, provider) =>
                        keys.XmlEncryptor = new SampleXmlEncryptor(provider));
                clock?.Register(services);
            }));
        if (inbox != null) app.UseKestrel(0);

        var database = await PrivatePostgresDatabase.MigrateAsync(context, connectionString, nexus, token);
        app.StartServer();
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var contexts = PostgresContext.GetDbContextCollection(context.ServiceCollection);
        database.Verify(contexts.GetDbContexts(services), nexus);
        var settings = services.GetRequiredService<IAppSettings>();
        if (settings.Environment.ToString() != environment || settings.NexusAppSettings.AppId != appId ||
            settings.NexusAppSettings.AppInstanceId != 0 || settings.DevelopmentSettings.LaunchExternalDependencies ||
            settings.DevelopmentSettings.SkipValidation || settings.Features.RateLimit.Disabled)
            throw new InvalidOperationException("Unexpected Razor host configuration.");

        if (inbox != null)
        {
            VerifyBrowserHost(services, inbox, root, app.ClientOptions.BaseAddress, initialAdmin);
            await InitialSetupDatabase.AssertUnclaimedAsync(app.Services);
        }
        return app;
    }

    private static string ContentRoot(Assembly assembly, bool browser)
    {
        if (browser)
        {
            var repository = Environment.GetEnvironmentVariable("DRN_BROWSER_REPOSITORY")
                             ?? throw new InvalidOperationException("Missing browser repository path.");
            return Path.GetFullPath(assembly.GetName().Name!, repository);
        }

        // Use the same build-provided content roots as WebApplicationFactory before binding the database.
        using var manifest = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "MvcTestingAppManifest.json"));
        using var roots = JsonDocument.Parse(manifest);
        return roots.RootElement.GetProperty(assembly.FullName!).GetString()
               ?? throw new InvalidOperationException("Missing Razor host content root.");
    }

    private static void Configure(DrnTestContext context, string root, string environment, int appId)
    {
        // Both web projects copy an appsettings.json to the integration output. Load the intended site's files.
        using var files = new ConfigurationManager();
        files.SetBasePath(root).AddJsonFile("appsettings.json").AddJsonFile($"appsettings.{environment}.json", true);
        files["Environment"] = environment;
        files["AllowedHosts"] = "127.0.0.1";
        files["Kestrel:Endpoints:All:Url"] = Address;
        files["DrnDevelopmentSettings:LaunchExternalDependencies"] = "false";
        files["DrnDevelopmentSettings:AutoMigrateDevelopment"] = "false";
        files["DrnDevelopmentSettings:Prototype"] = "false";
        files["DrnDevelopmentSettings:SkipValidation"] = "false";
        files["DrnAppFeatures:SeedKey"] = NewSeed(context);
        files["NexusAppSettings:AppId"] = appId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        files["NexusAppSettings:AppInstanceId"] = "0";
        files["NexusAppSettings:Keys:0:KeyMaterial"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        files["NexusAppSettings:Keys:0:Format"] = "Base64";
        files["NexusAppSettings:Keys:0:Default"] = "true";
        files["DataProtection:KeyDirectory"] = Path.Combine(context.GetTempPath(), "keys");
        // Keep structured NLog targets in the host's JSON. The factory flattens overrides into startup arguments.
        context.AddToConfiguration(new MemoryConfigurationSource
        {
            InitialData = files.AsEnumerable().Where(setting => setting.Value != null &&
                !setting.Key.StartsWith("NLog:", StringComparison.OrdinalIgnoreCase)).ToArray()
        });
        var configuration = context.BuildConfigurationRoot();
        using var configurationOwner = configuration as IDisposable;
        var endpoints = configuration.GetSection("Kestrel:Endpoints").GetChildren().ToArray();
        if (endpoints.Length != 1 || endpoints[0]["Url"] != Address)
            throw new InvalidOperationException("Unexpected listener configuration.");
    }

    private static string NewSeed(DrnTestContext context)
    {
        var validation = new SecureKeyAttribute { MinLength = 58 };
        var validationContext = new ValidationContext(context);
        string seed;
        do
        {
            seed = RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_", 64);
        } while (validation.GetValidationResult(seed, validationContext) != ValidationResult.Success);

        return seed;
    }

    private static void VerifyBrowserHost(IServiceProvider services, MailpitInbox inbox, string root, Uri origin,
        string? initialAdmin)
    {
        var addresses = services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        if (addresses == null || !addresses.Addresses.Any(address => new Uri(address) == origin) ||
            !addresses.Addresses.All(address => Uri.TryCreate(address, UriKind.Absolute, out var bound) &&
                bound.Scheme == Uri.UriSchemeHttp && bound.Host == "127.0.0.1" && bound.Port > 0))
            throw new InvalidOperationException("Expected the browser origin on a loopback-only host.");

        if (services.GetRequiredService<IdentityConfig>().InitialSystemAdminEmail != initialAdmin)
            throw new InvalidOperationException("Unexpected initial operator configuration.");
        var smtp = services.GetRequiredService<SmtpEmailSettings>();
        if (!smtp.Enabled || smtp.Host != inbox.SmtpHost || smtp.Port != inbox.SmtpPort ||
            smtp.Host is not ("localhost" or "127.0.0.1") || !inbox.WebAddress.IsLoopback)
            throw new InvalidOperationException("Unexpected SMTP binding.");

        var manifest = services.GetRequiredService<IViteManifest>();
        if (Path.TrimEndingDirectorySeparator(manifest.ManifestRootPath) != Path.Combine(root, "wwwroot") ||
            manifest.GetAllManifestItems().Count == 0)
            throw new InvalidOperationException("Missing browser assets.");
    }
}
