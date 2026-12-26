using DRN.Framework.Hosting.Identity;
using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;

namespace DRN.Framework.Testing.Providers;

/// <summary>Creates request cookies for DRN Identity tests.</summary>
public static class IdentityTicket
{
    /// <summary>
    /// Builds a Cookie header for a client-side ticket using the target request's path base and scheme.
    /// Defaults to an HTTPS root deployment. Preserves an existing valid session start.
    /// </summary>
    public static string CookieHeader(CookieAuthenticationOptions options, AuthenticationTicket ticket,
        PathString pathBase = default, string scheme = "https")
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentException.ThrowIfNullOrWhiteSpace(scheme);
        if (options.SessionStore != null)
            throw ExceptionFor.Configuration("Use SignInAsync to issue a cookie when SessionStore is configured.");
        var name = options.Cookie.Name;
        if (string.IsNullOrWhiteSpace(name) || options.TicketDataFormat == null)
            throw ExceptionFor.Configuration("Resolve the configured cookie options with a cookie name and ticket data format.");

        // Isolate Set-Cookie writes so the header contains only this ticket and its chunks.
        var http = new DefaultHttpContext { Request = { PathBase = pathBase, Scheme = scheme } };
        var manager = options.CookieManager ?? new ChunkingCookieManager();
        var cookie = options.Cookie.Build(http);
        IdentityApplicationCookieEvents.RecordSessionStart(ticket.Properties, options.TimeProvider ?? TimeProvider.System);
        manager.AppendResponseCookie(http, name, options.TicketDataFormat.Protect(ticket), cookie);
        var cookies = http.Response.GetTypedHeaders().SetCookie;
        if (cookies.Count == 0)
            throw ExceptionFor.Configuration("The configured cookie manager did not issue a cookie.");
        return string.Join("; ", cookies.Select(static item => $"{item.Name}={item.Value}"));
    }
}
