using System.Runtime.CompilerServices;
using System.Security.Claims;
using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace DRN.Framework.Hosting.Identity;

// Verify these member signatures and the renewal and sign-out tests when upgrading ASP.NET Core.
internal static class CookieHandlerAccess
{
    internal static bool TryGetRefreshExpiry(CookieAuthenticationHandler handler, out DateTimeOffset expiry)
    {
        var pending = RefreshExpiry(handler);
        expiry = pending.GetValueOrDefault();
        return pending.HasValue;
    }

    internal static void LimitRefreshExpiry(CookieAuthenticationHandler handler, DateTimeOffset deadline)
    {
        ref var expiry = ref RefreshExpiry(handler);
        if (expiry > deadline) expiry = deadline;
    }

    // Use the request's handler so ticket protection, session storage and write suppression still apply.
    internal static async Task RequestRefreshAsync(HttpContext http, string scheme, AuthenticationTicket ticket) =>
        RequestRefresh(await GetCookieHandlerAsync(http, scheme), ticket, null);

    // Revocation must clear the local ticket even when explicit sign-outs are forwarded.
    internal static async Task SignOutLocallyAsync(HttpContext http, string scheme) =>
        await HandleSignOutAsync(await GetCookieHandlerAsync(http, scheme), null);

    private static async Task<CookieAuthenticationHandler> GetCookieHandlerAsync(HttpContext http, string scheme)
    {
        var handlers = http.RequestServices.GetRequiredService<IAuthenticationHandlerProvider>();
        return await handlers.GetHandlerAsync(http, scheme) as CookieAuthenticationHandler
            ?? throw ExceptionFor.Configuration("Identity requires an application cookie handler.");
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_refreshExpiresUtc")]
    private static extern ref DateTimeOffset? RefreshExpiry(CookieAuthenticationHandler handler);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RequestRefresh")]
    private static extern void RequestRefresh(CookieAuthenticationHandler handler, AuthenticationTicket ticket, ClaimsPrincipal? replacedPrincipal);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "HandleSignOutAsync")]
    private static extern Task HandleSignOutAsync(CookieAuthenticationHandler handler, AuthenticationProperties? properties);
}
