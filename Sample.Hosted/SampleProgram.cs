using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Settings;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Hosted;

//https://learn.microsoft.com/en-us/aspnet/core/security/
public class SampleProgram : DrnProgramBase<SampleProgram>, IDrnProgram
{
    public static async Task Main(string[] args) => await RunAsync(args);

    protected override EndpointCollection<SampleProgram> ConfigureEndpointCollection() => Get.Endpoint;

    protected override Task AddServicesAsync(WebApplicationBuilder builder, IAppSettings appSettings, IScopedLog scopedLog)
        => Task.FromResult(builder.Services.AddSampleHostedServices(appSettings));

    protected override void ConfigureSwaggerOptions(DrnProgramSwaggerOptions options, IAppSettings appSettings)
    {
        base.ConfigureSwaggerOptions(options, appSettings);
        options.AddSwagger = true;
        options.AuthorizationPolicy = Get.Policy.SwaggerAccess;
    }

    protected override void ConfigurePages(DrnPageOptions options)
    {
        options.FaviconUrl = Get.Page.Asset.FaviconUrl;
        options.MfaRedirection.Enabled = true;
        options.Confirmation.FormPage = Get.Page.User.ConfirmEmail;
        options.Confirmation.ResetPasswordPage = Get.Page.User.ResetPassword;
    }

    protected override void ConfigureIdentityOptions(DrnIdentityOptions options)
    {
        // Strict is the default. Set Lax here to include completed sign-ins on external links.
        options.ApplicationCookie.Configure = static cookie => cookie.Cookie.SameSite = SameSiteMode.Strict;
        options.EmailConfirmation.Subject = "Confirm your email address for Sample";
        options.NotifyFactorChanges = true;
        options.AuthenticatorRecoveryRole = UserRoles.SystemAdmin;
    }
}
