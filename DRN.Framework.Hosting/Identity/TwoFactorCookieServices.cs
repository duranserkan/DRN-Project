using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;

namespace DRN.Framework.Hosting.Identity;

// Identity writes challenge cookies through HttpContext, outside the sign-in manager's virtual methods.
internal sealed class TwoFactorCookieServices(IServiceProvider services, List<Func<Task>>? deferredSignOuts)
    : IKeyedServiceProvider, ISupportRequiredService, IAuthenticationService
{
    private IAuthenticationService Authentication => services.GetRequiredService<IAuthenticationService>();

    internal static async Task<SignInResult> RunAsync(HttpContext http, Func<Task<SignInResult>> signIn,
        List<Func<Task>>? deferredSignOuts = null)
    {
        var original = http.RequestServices;
        http.RequestServices = new TwoFactorCookieServices(original, deferredSignOuts);
        try
        {
            return await signIn();
        }
        finally
        {
            http.RequestServices = original;
        }
    }

    public object? GetService(Type serviceType) =>
        serviceType == typeof(IAuthenticationService) ? this : services.GetService(serviceType);

    public object GetRequiredService(Type serviceType) =>
        serviceType == typeof(IAuthenticationService) ? this : services.GetRequiredService(serviceType);

    public object? GetKeyedService(Type serviceType, object? serviceKey) =>
        serviceKey == null && serviceType == typeof(IAuthenticationService)
            ? this
            : services is IKeyedServiceProvider keyed
                ? keyed.GetKeyedService(serviceType, serviceKey)
                : throw new InvalidOperationException("This service provider doesn't support keyed services.");

    public object GetRequiredKeyedService(Type serviceType, object? serviceKey) =>
        serviceKey == null && serviceType == typeof(IAuthenticationService)
            ? this
            : services is IKeyedServiceProvider keyed
                ? keyed.GetRequiredKeyedService(serviceType, serviceKey)
                : throw new InvalidOperationException("This service provider doesn't support keyed services.");

    public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
        // Inline login uses Identity's in-request challenge. Only browser flows need a challenge cookie.
        deferredSignOuts == null && scheme == IdentityConstants.TwoFactorUserIdScheme
            ? Task.CompletedTask
            : Authentication.SignInAsync(context, scheme, principal, properties);

    public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
    {
        if (deferredSignOuts == null || (scheme != IdentityConstants.TwoFactorUserIdScheme && scheme != IdentityConstants.ExternalScheme))
            return Authentication.SignOutAsync(context, scheme, properties);

        deferredSignOuts.Add(() => Authentication.SignOutAsync(context, scheme, properties));
        return Task.CompletedTask;
    }

    public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
        Authentication.AuthenticateAsync(context, scheme);

    public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
        Authentication.ChallengeAsync(context, scheme, properties);

    public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
        Authentication.ForbidAsync(context, scheme, properties);
}
