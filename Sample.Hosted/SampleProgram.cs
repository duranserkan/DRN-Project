using DRN.Framework.Hosting;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Settings;

namespace Sample.Hosted;

//https://learn.microsoft.com/en-us/aspnet/core/security/
public class SampleProgram : DrnProgramBase<SampleProgram>, IDrnProgram
{
    public static async Task Main(string[] args) => await RunAsync(args);

    protected override EndpointCollection<SampleProgram> ConfigureEndpointCollection() => SampleEndpointFor.EndpointCollection;

    protected override Task AddServicesAsync(WebApplicationBuilder builder, IAppSettings appSettings, IScopedLog scopedLog)
        => Task.FromResult(builder.Services.AddSampleHostedServices(appSettings));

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

    protected override void ConfigurePages(DrnPageOptions options)
    {
        options.FaviconUrl = "/images/100.jpeg";
        options.ServerErrorPage = Get.Page.Root.SomethingWentWrong;
        options.NotFoundPage = Get.Page.Root.NotFound;
        options.BadRequestPage = Get.Page.Root.BadRequest;
    }

    protected override void ConfigureIdentityOptions(DrnIdentityOptions options)
    {
        options.EmailConfirmation.Subject = "Confirm your email address for Sample";
        options.EmailConfirmation.ResultPage = Get.Page.User.ConfirmationResult;
    }
}
