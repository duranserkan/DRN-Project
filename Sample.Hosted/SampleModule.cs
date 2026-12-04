using DRN.Framework.SharedKernel.Extensions;
using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares.ApiErrors;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using DRN.Framework.Utils.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Sample.Application;
using Sample.Domain.SampleIdentity.Users;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using Sample.Hosted.Settings;
using Sample.Infra;
using Sample.Infra.Databases.DrnDataProtection;

namespace Sample.Hosted;

//https://learn.microsoft.com/en-us/aspnet/core/security/
public static class SampleModule
{
    public static IServiceCollection AddSampleHostedServices(this IServiceCollection services, IAppSettings settings)
    {
        var securitySettings = new AppSecuritySettings(settings.Features ?? throw ExceptionFor.Configuration("DrnAppFeatures configuration is required for security settings."));
        // Identity's fallback transport is appropriate only when sign-in does not depend on delivery.
        services.TryAddTransient<IEmailSender>(provider =>
        {
            var signIn = provider.GetRequiredService<IOptions<IdentityOptions>>().Value.SignIn;
            if (signIn.RequireConfirmedAccount || signIn.RequireConfirmedEmail)
                throw ExceptionFor.Configuration("Register an Identity email sender before requiring email confirmation in Sample.Hosted.");
            return new NoOpEmailSender();
        });

        services
            .AddSampleInfraServices()
            .AddSampleApplicationServices()
            .Configure<FormOptions>(options => options.MultipartBodyLengthLimit = 1000 * 1024) // size limit
            .AddIdentityApiEndpoints<SampleUser>(ConfigureIdentity(settings))
            .AddSignInManager<DrnSignInManager<SampleUser>>();

        // Identity replaces cookie events, so apply application customizations after its registration.
        services.ConfigureCookieAuthenticationOptions(settings);
        services.AddDrnIdentityMfaPolicies();
        services.Configure<DrnApiErrorOptions>(options =>
        {
            options.PathPrefixes = ["/Api"];
            options.HandleHtmxRequests = true;
        });
        services.Configure<DrnPageOptions>(options =>
        {
            options.FaviconUrl = "/images/100.jpeg";
            options.ServerErrorPage = Get.Page.Root.SomethingWentWrong;
            options.NotFoundPage = Get.Page.Root.NotFound;
            options.BadRequestPage = Get.Page.Root.BadRequest;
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
        services.AddDataProtection()
            .PersistKeysToDbContext<DrnDataProtectionContext>()
            .SetApplicationName(settings.GetAppSpecificName("DataProtection"))
            .AddKeyManagementOptions(options => options.XmlEncryptor = new SampleXmlEncryptor(securitySettings));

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

    private static Action<IdentityOptions> ConfigureIdentity(IAppSettings settings) => options =>
    {
        IdentitySettings.ApplyDefaults(options);

        var config = settings.Get<IdentityConfig>("Identity") ?? new IdentityConfig();
        options.SignIn.RequireConfirmedAccount = config.RequireConfirmedAccount;
        options.SignIn.RequireConfirmedEmail = config.RequireConfirmedEmail;
        options.SignIn.RequireConfirmedPhoneNumber = config.RequireConfirmedPhoneNumber;
    };
}
