using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

public static class IdentityEmailDelivery
{
    /// <summary>Use Razor confirmation messages and browser result pages with the fallback email transport.</summary>
    public static void RegisterFallbackWithConfirmationViews(IServiceCollection services)
    {
        RegisterFallback(services);
        services.TryAddTransient<IdentityConfirmationViews>();
        services.TryAddTransient(typeof(IEmailSender<>), typeof(IdentityMessageSender<>));
    }

    /// <summary>Register before AddIdentityApiEndpoints to guard Identity's fallback transport.</summary>
    public static void RegisterFallback(IServiceCollection services) =>
        services.TryAddTransient<IEmailSender>(provider =>
        {
            var smtp = provider.GetService<SmtpEmailSettings>();
            var required = RequiresDelivery(provider);
            if (smtp != null && (smtp.Enabled || (required && !string.IsNullOrWhiteSpace(smtp.Host))))
            {
                smtp.Validate(provider.GetRequiredService<IAppSettings>().IsDevelopmentEnvironment);
                return new SmtpEmailSender(smtp, provider.GetService<IHttpContextAccessor>(),
                    provider.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? default);
            }
            if (required)
                throw ExceptionFor.Configuration("Configure SMTP or register an Identity email sender before requiring email confirmation.");
            return new NoOpEmailSender();
        });

    public static async Task ValidateAsync<TUser>(IServiceProvider services) where TUser : class
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var required = RequiresDelivery(provider);
        var smtp = provider.GetService<SmtpEmailSettings>();
        if (!required && smtp?.Enabled != true)
            return;
        if (smtp == null)
            throw ExceptionFor.Configuration("Configure Smtp:FromAddress as noreply@<domain> before requiring Identity email delivery.");

        var development = provider.GetRequiredService<IAppSettings>().IsDevelopmentEnvironment;
        if (smtp.Enabled || !development)
            smtp.Validate(development);
        else
            smtp.ValidateFromAddress(development);
        provider.GetRequiredService<IEmailSender<TUser>>();
    }

    internal static async Task SendAsync(HttpContext context, Func<Task> send)
    {
        try
        {
            await send();
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested ||
            context.RequestServices?.GetService<IHostApplicationLifetime>()?.ApplicationStopping.IsCancellationRequested == true)
        {
            throw;
        }
        catch (Exception ex) when (ex is not SmtpDeliveryException)
        {
            // Custom senders can include recipients or message content in transport errors.
            throw new SmtpDeliveryException(SmtpDeliveryStage.Send);
        }
    }

    private static bool RequiresDelivery(IServiceProvider provider)
    {
        var options = provider.GetRequiredService<IOptions<IdentityOptions>>().Value.SignIn;
        return options.RequireConfirmedAccount || options.RequireConfirmedEmail;
    }
}
