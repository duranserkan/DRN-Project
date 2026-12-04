using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Settings;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Hosted;

//https://learn.microsoft.com/en-us/aspnet/core/security/
public class SampleProgram : DrnProgramBase<SampleProgram>, IDrnProgram
{
    public static async Task Main(string[] args) => await RunAsync(args);

    protected override EndpointCollection<SampleProgram> ConfigureEndpointCollection() => SampleEndpointFor.EndpointCollection;

    protected override Task AddServicesAsync(WebApplicationBuilder builder, IAppSettings appSettings, IScopedLog scopedLog)
        => Task.FromResult(builder.Services.AddSampleHostedServices(appSettings));

    protected override async Task ValidateServicesAsync(WebApplication application, IScopedLog scopeLog)
    {
        await base.ValidateServicesAsync(application, scopeLog);
        await using var scope = application.Services.CreateAsyncScope();
        var signIn = scope.ServiceProvider.GetRequiredService<IOptions<IdentityOptions>>().Value.SignIn;
        if (signIn.RequireConfirmedAccount || signIn.RequireConfirmedEmail)
            scope.ServiceProvider.GetRequiredService<IEmailSender<SampleUser>>();
    }

    protected override void ConfigureSwaggerOptions(DrnProgramSwaggerOptions options, IAppSettings appSettings)
    {
        base.ConfigureSwaggerOptions(options, appSettings);
        options.AddSwagger = true;
        options.AuthorizationPolicy = Get.Policy.SwaggerAccess;
    }

    protected override MfaRedirectionConfig ConfigureMFARedirection()
        => new(Get.Page.User.Management.EnableAuthenticator,
            Get.Page.User.LoginWith2Fa, Get.Page.User.Login,
            Get.Page.User.Logout, Get.Page.All);

}
