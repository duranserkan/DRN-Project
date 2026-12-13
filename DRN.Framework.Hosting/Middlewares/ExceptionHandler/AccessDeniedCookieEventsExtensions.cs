using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace DRN.Framework.Hosting.Middlewares.ExceptionHandler;

public static class AccessDeniedCookieEventsExtensions
{
    private static readonly object SavedRedirect = new();

    /// <summary>
    /// Preserves the denied request's reference for <see cref="AccessDeniedPageModel"/> on 302 cookie redirects.
    /// </summary>
    /// <remarks>
    /// Requires MVC TempData services. Call on the active events instance after assigning other redirect callbacks.
    /// The existing callback runs first. Started responses and nonredirect responses remain unchanged.
    /// </remarks>
    public static void PreserveAccessDeniedRequestId(this CookieAuthenticationEvents events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var redirectToAccessDenied = events.OnRedirectToAccessDenied;
        events.OnRedirectToAccessDenied = async context =>
        {
            await redirectToAccessDenied(context);
            if (context.Response.HasStarted || context.Response.StatusCode != StatusCodes.Status302Found)
                return;

            // A host may already wrap its own callback before DRN wraps the final Identity events.
            var items = context.HttpContext.Items;
            if (items.TryGetValue(SavedRedirect, out var saved) && ReferenceEquals(saved, context))
                return;

            var tempData = context.HttpContext.RequestServices.GetRequiredService<ITempDataDictionaryFactory>()
                .GetTempData(context.HttpContext);
            tempData[AccessDeniedPageModel.RequestIdTempDataKey] = context.HttpContext.TraceIdentifier;
            tempData.Save();
            items[SavedRedirect] = context;
        };
    }
}
