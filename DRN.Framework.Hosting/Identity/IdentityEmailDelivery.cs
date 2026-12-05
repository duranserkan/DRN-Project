using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

public static class IdentityEmailDelivery
{
    /// <summary>Register before AddIdentityApiEndpoints to guard Identity's fallback transport.</summary>
    public static void RegisterFallback(IServiceCollection services) =>
        services.TryAddTransient<IEmailSender>(provider =>
        {
            if (RequiresDelivery(provider))
                throw ExceptionFor.Configuration("Register an Identity email sender before requiring email confirmation.");
            return new NoOpEmailSender();
        });

    public static async Task ValidateAsync<TUser>(IServiceProvider services) where TUser : class
    {
        await using var scope = services.CreateAsyncScope();
        if (RequiresDelivery(scope.ServiceProvider))
            scope.ServiceProvider.GetRequiredService<IEmailSender<TUser>>();
    }

    private static bool RequiresDelivery(IServiceProvider provider)
    {
        var options = provider.GetRequiredService<IOptions<IdentityOptions>>().Value.SignIn;
        return options.RequireConfirmedAccount || options.RequireConfirmedEmail;
    }
}
