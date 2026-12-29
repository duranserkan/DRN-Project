using DRN.Framework.Utils.Scope;

namespace DRN.Framework.Hosting;

public static class ScopeContextExtensions
{
    extension(ScopeContext)
    {
        /// <summary>Application cookies for the active DRN HTTP request.</summary>
        /// <exception cref="InvalidOperationException">No active request is available.</exception>
        public static ScopeCookies Cookies
        {
            get
            {
                var services = ScopeContext.Services;
                var context = RequireRequest(services, "Cookies");
                return new ScopeCookies(context, services.GetService<AppCookieRegistry>());
            }
        }

        /// <summary>Select a content security policy for the active DRN HTTP response.</summary>
        /// <exception cref="InvalidOperationException">No active request is available.</exception>
        public static ScopeCsp Csp => new(RequireRequest(ScopeContext.Services, "Csp"));
    }

    private static HttpContext RequireRequest(IServiceProvider services, string member) =>
        services?.GetService<IHttpContextAccessor>()?.HttpContext
        ?? throw new InvalidOperationException($"ScopeContext.{member} requires an active DRN HTTP request.");
}
