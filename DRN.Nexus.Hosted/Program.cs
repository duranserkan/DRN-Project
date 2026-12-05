using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Settings;
using DRN.Nexus.Application;
using DRN.Nexus.Domain.NexusIdentity.Users;

namespace DRN.Nexus.Hosted;

public class NexusProgram : DrnProgramBase<NexusProgram>, IDrnProgram
{
    public static async Task Main(string[] args) => await RunAsync(args);

    protected override EndpointCollection<NexusProgram> ConfigureEndpointCollection() => NexusEndpointFor.EndpointCollection;

    protected override Task AddServicesAsync(WebApplicationBuilder builder, IAppSettings appSettings, IScopedLog scopedLog)
        => Task.FromResult(builder.Services.AddNexusHostedServices(appSettings));

    protected override async Task ValidateServicesAsync(WebApplication application, IScopedLog scopeLog)
    {
        await base.ValidateServicesAsync(application, scopeLog);
        await IdentityEmailDelivery.ValidateAsync<NexusUser>(application.Services);
    }

#pragma warning disable S125 // Keep this opt-in example to show how a host maps MFA redirects to its Identity pages.
    // protected override MfaRedirectionConfig ConfigureMFARedirection()
    //     => new(PageFor.UserManagement.EnableAuthenticator, PageFor.User.LoginWith2Fa,
    //         PageFor.User.Login, PageFor.User.Logout, PageFor.GetAllPages());
#pragma warning restore S125

    protected override void ConfigureApplicationPreScopeStart(WebApplication application, IAppSettings appSettings)
    {
        base.ConfigureApplicationPreScopeStart(application, appSettings);
        application.UseStaticFiles();
    }
}
