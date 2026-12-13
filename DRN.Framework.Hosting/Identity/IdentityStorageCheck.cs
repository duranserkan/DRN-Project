using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal sealed class IdentityStorageCheck<TUser>(IServiceProvider services) : IHostedService, IDrnStartupCheck where TUser : class
{
    private readonly Lazy<Task> _validation = new(() => ValidateStorageAsync(services));

    public Task StartAsync(CancellationToken cancellationToken) => ValidateAsync(cancellationToken);
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task ValidateAsync(CancellationToken cancellationToken = default) => _validation.Value;

    private static async Task ValidateStorageAsync(IServiceProvider services)
    {
        var settings = services.GetService<IAppSettings>();
        if (settings?.IsDevelopmentEnvironment ?? services.GetService<IHostEnvironment>()?.IsDevelopment() == true)
            return;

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
