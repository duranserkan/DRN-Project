using DRN.Framework.SharedKernel.Extensions;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares.ApiErrors;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using DRN.Framework.Utils.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Sample.Application;
using Sample.Domain.SampleIdentity.Users;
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
        services
            .AddSampleInfraServices()
            .AddSampleApplicationServices()
            .Configure<FormOptions>(options => options.MultipartBodyLengthLimit = 1000 * 1024) // size limit
            .AddDrnIdentity<SampleUser, SampleSignInManager>();
        services.AddOptions<IdentityOptions>().Configure<IdentityConfig>((options, config) =>
        {
            options.SignIn.RequireConfirmedAccount = config.RequireConfirmedAccount;
            options.SignIn.RequireConfirmedPhoneNumber = config.RequireConfirmedPhoneNumber;
        });

        // Identity replaces cookie events, so apply application customizations after its registration.
        services.ConfigureCookieAuthenticationOptions(settings);
        services.Configure<DrnApiErrorOptions>(options =>
        {
            options.PathPrefixes = ["/Api"];
            options.HandleHtmxRequests = true;
        });
        services.AddAuthorizationBuilder()
            .AddPolicy(Get.Policy.QaApi, policy => policy
                .AddAuthenticationSchemes(IdentityConstants.BearerScheme)
                .RequireAuthenticatedUser())
            .AddPolicy(Get.Policy.SwaggerAccess, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context => settings.IsDevelopmentEnvironment ||
                    context.User.IsInRole(UserRoles.SystemAdmin) ||
                    context.User.HasClaim(claim => claim.Type == UserClaims.SwaggerAccess &&
                        bool.TryParse(claim.Value, out var enabled) && enabled)))
            .AddPolicy(Get.Policy.TestPagesAccess, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(context => settings.IsDevelopmentEnvironment ||
                    context.User.IsInRole(UserRoles.SystemAdmin) ||
                    context.User.HasClaim(claim => claim.Type == UserClaims.TestPagesAccess &&
                        bool.TryParse(claim.Value, out var enabled) && enabled)));

        //https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview
        //https://www.nuget.org/packages/Microsoft.AspNetCore.DataProtection.EntityFrameworkCore/
        var protection = services.AddDataProtection()
            .PersistKeysToDbContext<DrnDataProtectionContext>()
            .SetApplicationName(settings.GetAppSpecificName("DataProtection"));
        var thumbprint = settings.GetValue<string>("DataProtection:CertificateThumbprint")?.Trim();
        if (!string.IsNullOrEmpty(thumbprint))
            protection.ProtectKeysWithCertificate(thumbprint);
        else
        {
            services.AddOptions<KeyManagementOptions>()
                .Configure<IAppSecuritySettings>((options, securitySettings) => options.XmlEncryptor = new SampleXmlEncryptor(securitySettings));
        }

        //.AddPersonalDataProtection<>()
        services.AddServicesWithAttributes();

        return services;
    }

    private static void ConfigureCookieAuthenticationOptions(this IServiceCollection services, IAppSettings settings)
    {
        services.ConfigureApplicationCookie(options =>
        {
            options.ExpireTimeSpan = TimeSpan.FromHours(24);
            options.SlidingExpiration = true;
            options.ClaimsIssuer = settings.ApplicationName.ToPascalCase();
            options.Cookie.IsEssential = true;
            options.Cookie.Name = settings.GetAppSpecificName("Identity");
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.LoginPath = Get.Page.User.Login;
            options.LogoutPath = Get.Page.User.Logout;
            options.AccessDeniedPath = Get.Page.Root.AccessDenied;
            options.ReturnUrlParameter = Get.ViewDataKeys.ReturnUrl;
            options.Events.PreserveAccessDeniedRequestId();
        });
    }
}
