using DRN.Framework.Hosting.Identity;
using DRN.Framework.Testing.Contexts.Mailpit;
using DRN.Framework.Testing.Contexts.Postgres;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Logging;
using Microsoft.AspNetCore.Builder;

namespace DRN.Framework.Testing.Extensions;

public static class WebApplicationBuilderExtensions
{
    /// <summary>
    /// Launches external dependencies in a container such as postgresql and wires settings such as connection strings for dev environment if LaunchExternalDependencies feature is enabled
    /// </summary>
    public static async Task<ExternalDependencyLaunchResult> LaunchExternalDependenciesAsync(
        this WebApplicationBuilder builder, IScopedLog? scopedLog, IAppSettings appSettings,
        ExternalDependencyLaunchOptions? options = null)
    {
        options ??= new ExternalDependencyLaunchOptions();
        var result = new ExternalDependencyLaunchResult(appSettings);
        if (!result.Launch)
            return result;

        scopedLog?.AddToActions("Launching External dependencies...");
        var postgresCollection = await PostgresContext.LaunchPostgresAsync(builder, appSettings, options);
        result.PostgresCollection = postgresCollection;

        if (options.MailpitContainerSettings is { } settings)
        {
            var container = MailpitContext.BuildContainer(settings, reuse: true);
            try { await container.StartAsync(); }
            catch
            {
                try { await container.DisposeAsync(); }
                catch (Exception cleanupFailure)
                {
                    try
                    {
                        scopedLog?.Add("MailpitCleanupFailure.Type", cleanupFailure.GetType().FullName ?? cleanupFailure.GetType().Name);
                        scopedLog?.Add("MailpitCleanupFailure.Stack", cleanupFailure.StackTrace ?? string.Empty);
                    }
                    catch (Exception) { /* Preserve the startup failure if the diagnostic sink also fails. */ }
                }
                throw;
            }
            var inbox = new MailpitInbox(container);
            var sender = builder.Configuration[$"{SmtpEmailSettings.Section}:FromAddress"];
            builder.Configuration.AddInMemoryCollection(inbox.SmtpConfiguration(sender));
            result.MailpitSmtpHost = inbox.SmtpHost;
            result.MailpitSmtpPort = inbox.SmtpPort;
            result.MailpitWebAddress = inbox.WebAddress;
            scopedLog?.AddToActions($"Mailpit inbox: {inbox.WebAddress}");
        }

        scopedLog?.AddToActions("External dependencies launched");
        scopedLog?.AddProperties("Dependencies", result);

        return result;
    }
}

public class ExternalDependencyLaunchOptions
{
    public MailpitContainerSettings? MailpitContainerSettings { get; init; }

    public PostgresContainerSettings PostgresContainerSettings { get; init; } = new()
    {
        Reuse = true,
        HostPort = 5432
    };
}

public class ExternalDependencyLaunchResult(IAppSettings appSettings)
{
    [Sensitive]
    public string? MailpitSmtpHost { get; internal set; }
    public int? MailpitSmtpPort { get; internal set; }
    [Sensitive(false, Justification = "Local Mailpit UI root without credentials or message data.")]
    public Uri? MailpitWebAddress { get; internal set; }

    [IgnoreLog]
    [Sensitive]
    public PostgresCollection? PostgresCollection { get; internal set; }
    [Sensitive]
    public string PostgresConnection => PostgresCollection?.PostgresContainer?.GetConnectionString() ?? "";
    [Sensitive]
    public string PostgresPrototypeConnection => PostgresCollection?.PostgresPrototypeContainer?.GetConnectionString() ?? "";

    /// <summary>
    /// External dependencies will be launched as test containers for development purposes when following conditions satisfied:
    /// <list type="bullet|number|table">
    /// <item>
    /// <term>Environment</term>
    /// <description>is Development</description>
    /// </item>
    /// <item>
    /// <term>LaunchFlag</term>
    /// <description>is true(Check AppSettings.Features.LaunchExternalDependencies).</description>
    /// </item>
    /// <item>
    /// <term>Application</term>
    /// <description>is not created in a test(drnTestContext.IsRunning should be false)</description>
    /// </item>
    /// <item>
    /// <term>Application</term>
    /// <description>is not temporary(Check AppSettings.Features.TemporaryApplication)</description>
    /// </item>
    /// </list>
    /// </summary>
    public bool Launch { get; } = !TestEnvironment.DrnTestContextEnabled
                                  && appSettings.IsDevelopmentEnvironment
                                  && appSettings.DevelopmentSettings.LaunchExternalDependencies
                                  && !appSettings.DevelopmentSettings.TemporaryApplication;
}
