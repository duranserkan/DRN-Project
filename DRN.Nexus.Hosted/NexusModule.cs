using DRN.Framework.Utils.Settings;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares.ApiErrors;
using DRN.Nexus.Application;
using DRN.Nexus.Domain.NexusIdentity.Users;
using DRN.Nexus.Hosted.Settings;
using DRN.Nexus.Infra;
using Microsoft.AspNetCore.DataProtection;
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
            .AddDrnIdentity<NexusUser>();
        //.AddPersonalDataProtection<>() //todo: enable personal data protection

        var protection = services.AddDataProtection()
            .SetApplicationName(settings.GetValue<string>("DataProtection:ApplicationName")?.Trim() is { Length: > 0 } name ? name : "DRN.Nexus.Identity");
        var directory = settings.GetValue<string>("DataProtection:KeyDirectory")?.Trim();
        if (!string.IsNullOrEmpty(directory))
        {
            if (!Path.IsPathFullyQualified(directory))
                throw ExceptionFor.Configuration("DataProtection:KeyDirectory must be an absolute path on persistent storage.");
            protection.PersistKeysToFileSystem(new DirectoryInfo(directory));
        }
        var thumbprint = settings.GetValue<string>("DataProtection:CertificateThumbprint")?.Trim();
        if (!string.IsNullOrEmpty(thumbprint)) protection.ProtectKeysWithCertificate(thumbprint);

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
