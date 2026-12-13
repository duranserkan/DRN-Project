using DRN.Framework.Hosting;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Settings;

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
    }

    protected override void ConfigureApplicationPostScopeStart(WebApplication application, IAppSettings appSettings)
    {
        base.ConfigureApplicationPostScopeStart(application, appSettings);
        application.UseStatusCodePages(async status =>
        {
            var http = status.HttpContext;
            if (http.Response.StatusCode != StatusCodes.Status429TooManyRequests ||
                !HttpMethods.IsPost(http.Request.Method) ||
                http.GetEndpoint()?.Metadata.GetMetadata<PageActionDescriptor>()?.ViewEnginePath != Get.Page.User.ResetPassword ||
                !ErrorPageRenderer.WantsHtml(http))
                return;

            var wait = int.TryParse(http.Response.Headers.RetryAfter.ToString(), out var seconds) && seconds > 0
                ? $"Wait {seconds} seconds"
                : "Wait one minute";
            http.Response.ContentType = "text/html; charset=utf-8";
            http.Response.Headers.CacheControl = "no-store";
            await http.Response.WriteAsync($"""
                <!doctype html><html lang="en"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <title>Reset password</title></head><body><main>
                <h1>Too many attempts</h1>
                <p>{wait} before submitting your reset code and new password again.</p>
                <a href="?">Return to reset password</a>
                </main></body></html>
                """, http.RequestAborted);
        });
    }

    protected override void ConfigureIdentityOptions(DrnIdentityOptions options)
        => options.EmailConfirmation.Subject = "Confirm your email address for Sample";
}
