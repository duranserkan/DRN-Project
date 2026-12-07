using DRN.Framework.Utils.Settings;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares.ApiErrors;
using DRN.Nexus.Application;
using DRN.Nexus.Domain.NexusIdentity.Users;
using DRN.Nexus.Hosted.Settings;
using DRN.Nexus.Infra;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DRN.Nexus.Hosted;

public static class NexusModule
{
    public static IServiceCollection AddNexusHostedServices(this IServiceCollection services, IAppSettings settings)
    {
        services.TryAddSingleton(settings);
        services
            .AddNexusInfraServices()
            .AddNexusApplicationServices()
            .Configure<FormOptions>(options => options.MultipartBodyLengthLimit = 1000 * 1024) // size limit
            //.ConfigureCookieAuthenticationOptions(settings) //todo: update with nexus implementation
            .AddConfirmedIdentityApiEndpoints<NexusUser>(Get.Endpoint.User.Identity.RegisterController.ConfirmEmail);
        //.AddPersonalDataProtection<>() //todo: enable personal data protection

        services.AddOptions<IdentityOptions>().Configure<NexusIdentityConfig>((options, config) =>
        {
            options.SignIn.RequireConfirmedAccount = config.RequireConfirmedAccount;
            options.SignIn.RequireConfirmedPhoneNumber = config.RequireConfirmedPhoneNumber;
        });
        services.Configure<DrnApiErrorOptions>(options => options.PathPrefixes = ["/Api"]);
        services.AddServicesWithAttributes();

        return services;
    }
}
