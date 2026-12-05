using DRN.Framework.Utils.Settings;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares.ApiErrors;
using DRN.Nexus.Application;
using DRN.Nexus.Domain.NexusIdentity.Users;
using DRN.Nexus.Hosted.Settings;
using DRN.Nexus.Infra;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;

namespace DRN.Nexus.Hosted;

public static class NexusModule
{
    public static IServiceCollection AddNexusHostedServices(this IServiceCollection services, IAppSettings settings)
    {
        IdentityEmailDelivery.RegisterFallbackWithConfirmationViews<NexusUser>(services, Get.Endpoint.User.Identity.RegisterController.ConfirmEmail);
        services
            .AddNexusInfraServices()
            .AddNexusApplicationServices()
            .Configure<FormOptions>(options => options.MultipartBodyLengthLimit = 1000 * 1024) // size limit
            //.ConfigureCookieAuthenticationOptions(settings) //todo: update with nexus implementation
            .AddIdentityApiEndpoints<NexusUser>(ConfigureIdentity(settings))
            .AddSignInManager<DrnSignInManager<NexusUser>>();
        //.AddPersonalDataProtection<>() //todo: enable personal data protection

        services.AddConfirmedEmailAuthentication<NexusUser>();
        services.AddDrnIdentityMfaPolicies();
        services.Configure<DrnApiErrorOptions>(options => options.PathPrefixes = ["/Api"]);
        services.AddServicesWithAttributes();

        return services;
    }


    private static Action<IdentityOptions> ConfigureIdentity(IAppSettings settings) => options =>
    {
        IdentitySettings.ApplyDefaults(options);

        var config = settings.Get<NexusIdentityConfig>("Identity") ?? new NexusIdentityConfig();
        options.SignIn.RequireConfirmedAccount = config.RequireConfirmedAccount;
        options.SignIn.RequireConfirmedPhoneNumber = config.RequireConfirmedPhoneNumber;
    };
}
