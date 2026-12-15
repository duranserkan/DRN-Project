using System.Security.Claims;
using DRN.Framework.Hosting.Logging;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace DRN.Framework.Hosting.Identity;

internal sealed class ConfirmedEmailHandler<TUser, THandler>(IServiceProvider services) : IAuthenticationSignInHandler
    where TUser : class where THandler : class, IAuthenticationSignInHandler
{
    private readonly THandler _handler = ActivatorUtilities.GetServiceOrCreateInstance<THandler>(services);
    private HttpContext? _context;
    private Task<AuthenticateResult>? _authentication;

    public Task InitializeAsync(AuthenticationScheme scheme, HttpContext context)
    {
        _context = context;
        _authentication = null;
        return _handler.InitializeAsync(new AuthenticationScheme(scheme.Name, scheme.DisplayName, typeof(THandler)), context);
    }

    public Task<AuthenticateResult> AuthenticateAsync() => _authentication ??= AuthenticateConfirmedUserAsync();

    private async Task<AuthenticateResult> AuthenticateConfirmedUserAsync()
    {
        var result = await _handler.AuthenticateAsync();
        if (!result.Succeeded)
            return result;

        var users = services.GetRequiredService<UserManager<TUser>>();
        var user = await users.GetUserAsync(result.Principal);
        if (user == null || !await users.IsEmailConfirmedAsync(user) ||
            !await ConfirmedEmailAuthentication.IsTicketCurrentAsync(services, user, result.Principal))
        {
            await users.LogIdentityEventAsync(user, HostingLogEvents.IdentityRevocation, "rejected", "bearer_rejected", LogLevel.Warning,
                _context ?? services.GetService<IHttpContextAccessor>()?.HttpContext);
            return AuthenticateResult.Fail("Account confirmation required.");
        }

        return result;
    }

    public Task ChallengeAsync(AuthenticationProperties? properties) => _handler.ChallengeAsync(properties);
    public Task ForbidAsync(AuthenticationProperties? properties) => _handler.ForbidAsync(properties);
    public Task SignInAsync(ClaimsPrincipal user, AuthenticationProperties? properties) => _handler.SignInAsync(user, properties);
    public Task SignOutAsync(AuthenticationProperties? properties) => _handler.SignOutAsync(properties);
}
