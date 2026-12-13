using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares.ApiErrors;
using DRN.Framework.Utils.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sample.Application;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using Sample.Hosted.Identity;
using Sample.Hosted.Settings;
using Sample.Infra;
using Sample.Infra.Databases.DrnDataProtection;

namespace Sample.Hosted;

//https://learn.microsoft.com/en-us/aspnet/core/security/
public static class SampleModule
{
    public static IServiceCollection AddSampleHostedServices(this IServiceCollection services, IAppSettings settings)
    {
        if (settings.Features is null)
            throw ExceptionFor.Configuration("DrnAppFeatures configuration is required for security settings.");
        services.TryAddSingleton(settings);
        services
            .AddSampleInfraServices()
            .AddSampleApplicationServices()
            .Configure<FormOptions>(options => options.MultipartBodyLengthLimit = 1000 * 1024)
            .Configure<DrnApiErrorOptions>(options =>
            {
                options.PathPrefixes = [Get.Route.ApiPrefix];
                options.HandleHtmxRequests = true;
            });

        services.AddDrnIdentity<SampleUser, SampleSignInManager>();
        services.AddOptions<IdentityOptions>().Configure<IdentityConfig>((options, config) =>
        {
            options.SignIn.RequireConfirmedAccount = config.RequireConfirmedAccount;
            options.SignIn.RequireConfirmedPhoneNumber = config.RequireConfirmedPhoneNumber;
        });
        services.AddSampleAuthorizationPolicies(settings);

        //https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview
        //https://www.nuget.org/packages/Microsoft.AspNetCore.DataProtection.EntityFrameworkCore/
        var protection = services.AddDataProtection()
            .PersistKeysToDbContext<DrnDataProtectionContext>()
            .SetApplicationName(settings.GetValue<string>("DataProtection:ApplicationName")?.Trim() is { Length: > 0 } name ? name : "DRN.Sample.Identity");
        var thumbprint = settings.GetValue<string>("DataProtection:CertificateThumbprint")?.Trim();
        if (!string.IsNullOrEmpty(thumbprint))
            protection.ProtectKeysWithCertificate(thumbprint);
        else
            services.AddOptions<KeyManagementOptions>()
                .Configure<IAppSecuritySettings>((options, securitySettings)
                    => options.XmlEncryptor = new SampleXmlEncryptor(securitySettings));

        //.AddPersonalDataProtection<>()
        services.AddServicesWithAttributes();

        return services;
    }
}
