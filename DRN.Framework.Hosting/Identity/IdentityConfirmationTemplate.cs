using DRN.Framework.Hosting.Extensions;
using DRN.Framework.Hosting.Middlewares;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Values shared by the built-in and host-provided Identity confirmation templates.</summary>
public static class IdentityConfirmationTemplate
{
    /// <summary>Returns the application name used in confirmation pages and emails.</summary>
    public static string GetApplicationName(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.RequestServices.GetService<IAppSettings>()?.ApplicationName ??
               context.RequestServices.GetRequiredService<IHostEnvironment>().ApplicationName;
    }

    /// <summary>Returns the local sign-in URL with the request's path base, if configured.</summary>
    public static string? GetSignInUrl(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var services = context.RequestServices;
        var options = services.GetRequiredService<IOptions<IdentityConfirmationOptions>>();
        var login = options.Value.SignInUrl ?? services.GetService<MfaRedirectionOptions>()?.LoginUrl;
        return login == null ? null : ResolveLocalSignInUrl(context.Request, login);
    }

    internal static string? ResolveLocalSignInUrl(HttpRequest request, string login)
    {
        var resolved = request.ApplicationUrl(login);
        return RedirectHttpResult.IsLocalUrl(resolved) ? resolved : null;
    }
}
