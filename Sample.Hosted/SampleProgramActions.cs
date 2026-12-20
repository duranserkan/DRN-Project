#if DEBUG
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Testing.Contexts.Mailpit;
using DRN.Framework.Testing.Contexts.Postgres;
using DRN.Framework.Testing.Extensions;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Settings;

namespace Sample.Hosted;

/// <summary>
/// Implementing class must have a public parameterless constructor. 
/// Classes without parameterless constructors will be skipped during initialization.
/// Only one implementation of this interface is allowed in the assembly.
/// Multiple implementations will cause the application startup to fail.
/// </summary>
public class SampleProgramActions : DrnProgramActions
{
    public override async Task ApplicationBuilderCreatedAsync<TProgram>(
        TProgram program, WebApplicationBuilder builder,
        IAppSettings appSettings, IScopedLog scopedLog)
    {
        var launchOptions = new ExternalDependencyLaunchOptions
        {
            MailpitContainerSettings = new MailpitContainerSettings { SmtpHostPort = 6025, WebHostPort = 6825 },
            PostgresContainerSettings = new PostgresContainerSettings
            {
                Reuse = true,
                HostPort = 6432 //to keep the default port free for other usages
            }
        };
        var dependencies = await builder.LaunchExternalDependenciesAsync(scopedLog, appSettings, launchOptions);

        // Only the local inbox gets a default operator. An explicit blank disables setup.
        const string adminEmailKey = "Identity:InitialSystemAdminEmail";
        if (dependencies.MailpitSmtpHost != null && builder.Configuration[adminEmailKey] == null)
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { [adminEmailKey] = "admin@sample.com" });
    }
}
#endif
