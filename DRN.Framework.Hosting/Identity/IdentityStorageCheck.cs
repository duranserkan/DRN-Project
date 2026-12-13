using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

// Temporary DRN hosts and standard hosted services must run the same check once per host.
internal abstract class IdentityStartupCheck(Func<Task> validate) : IHostedService, IDrnStartupCheck
{
    private readonly Lazy<Task> _validation = new(validate);

    internal static bool IsDevelopment(IServiceProvider services) =>
        services.GetService<IAppSettings>()?.IsDevelopmentEnvironment ?? services.GetService<IHostEnvironment>()?.IsDevelopment() == true;

    internal static void Register<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TCheck>(IServiceCollection services)
        where TCheck : IdentityStartupCheck
    {
        if (services.Any(service => service.ServiceType == typeof(TCheck))) return;
        services.AddSingleton<TCheck>();
        services.AddSingleton<IDrnStartupCheck>(provider => provider.GetRequiredService<TCheck>());
        services.AddHostedService(provider => provider.GetRequiredService<TCheck>());
    }

    public Task StartAsync(CancellationToken cancellationToken) => ValidateAsync(cancellationToken);
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task ValidateAsync(CancellationToken cancellationToken = default) => _validation.Value;
}

internal sealed class IdentityStorageCheck<TUser>(IServiceProvider services)
    : IdentityStartupCheck(() => ValidateStorageAsync(services)) where TUser : class
{
    private static async Task ValidateStorageAsync(IServiceProvider services)
    {
        if (IsDevelopment(services)) return;

        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        if (provider.GetService<IAppSecuritySettings>() is AppSecuritySettings security)
            security.RequirePrivateSeed();
        var options = provider.GetRequiredService<IOptions<DrnIdentityOptions>>().Value;
        if (options.ValidateDataProtection != null)
            options.ValidateDataProtection(provider);
        else
        {
            var keys = provider.GetRequiredService<IOptions<KeyManagementOptions>>().Value;
            if (keys.XmlRepository == null || keys.XmlEncryptor is null or NullXmlEncryptor ||
                provider.GetService<IDataProtectionProvider>() is null or EphemeralDataProtectionProvider)
                throw ExceptionFor.Configuration("Identity requires a persistent, protected Data Protection key ring outside Development. " +
                    "Configure key storage and encryption or supply DrnIdentityOptions.ValidateDataProtection for platform-managed keys.");
        }
        if (provider.GetService<IUserStore<TUser>>() is not (IIdentityAttemptStore<TUser> and IStagedIdentityStore<TUser>))
            throw ExceptionFor.Configuration("Identity requires an attempt store with staged updates. Register AddDrnEntityFrameworkStores or equivalent.");
    }
}
