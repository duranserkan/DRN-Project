using Microsoft.AspNetCore.Builder;

namespace DRN.Framework.Hosting.Consent;

public static class CookieConsentExtensions
{
    public static ConsentCookie ToConsentCookieModel(this HttpContext httpContext, CookiePolicyOptions options)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        return options.ConsentCookie.Name is { } name
            ? new ConsentCookie(name, httpContext.Request.Cookies[name])
            : new ConsentCookie(string.Empty, null);
    }
}
