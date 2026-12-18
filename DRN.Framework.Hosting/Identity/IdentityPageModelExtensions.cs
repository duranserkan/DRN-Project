using System.Net;
using DRN.Framework.Hosting.Extensions;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

/// <summary>Razor PageModel helpers for Identity validation errors and restricted MFA redirects.</summary>
public static class IdentityPageModelExtensions
{
    /// <summary>Adds all errors from <paramref name="result"/> to <see cref="PageModel.ModelState"/>.</summary>
    public static void AddIdentityErrors(
        this PageModel pageModel,
        IdentityResult result,
        Func<IdentityError, string>? fieldSelector = null)
    {
        ArgumentNullException.ThrowIfNull(pageModel);
        ArgumentNullException.ThrowIfNull(result);
        foreach (var error in result.Errors)
            pageModel.ModelState.AddModelError(fieldSelector?.Invoke(error) ?? string.Empty, error.Description);
    }

    /// <summary>Adds <see cref="IdentityResult"/> errors to <see cref="PageModel.ModelState"/> and returns <see cref="PageModel.Page()"/>.</summary>
    public static PageResult PageWithIdentityErrors(
        this PageModel pageModel,
        IdentityResult result,
        Func<IdentityError, string>? fieldSelector = null)
    {
        pageModel.AddIdentityErrors(result, fieldSelector);
        return pageModel.Page();
    }

    /// <summary>Keep the form visible when email admission fails. HTMX uses the existing problem response.</summary>
    public static IActionResult EmailQueueUnavailable(this PageModel pageModel,
        string detail = "Email is temporarily unavailable. Please try again in a few minutes.")
    {
        ArgumentNullException.ThrowIfNull(pageModel);
        if (pageModel.Request.Headers["HX-Request"] is ["true"])
        {
            ScopeContext.Problem.Detail = detail;
            return pageModel.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        pageModel.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        pageModel.ModelState.AddModelError(string.Empty, detail);
        return pageModel.Page();
    }

    /// <summary>
    /// Signs in the user with a short-lived restricted MFA setup cookie and redirects to the authenticator setup page.
    /// Uses <paramref name="setupPageName"/> when provided; otherwise resolves the configured or discovered setup destination from <see cref="DrnPageOptions"/>.
    /// </summary>
    public static async Task<IActionResult> RedirectToMfaSetupAsync<TUser>(
        this PageModel pageModel,
        SignInManager<TUser> signInManager,
        TUser user,
        TimeProvider timeProvider,
        string? setupPageName = null) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(pageModel);
        ArgumentNullException.ThrowIfNull(signInManager);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (setupPageName != null)
            ArgumentException.ThrowIfNullOrWhiteSpace(setupPageName);

        var redirect = RedirectToMfaDestination(
            pageModel,
            setupPageName,
            static mfa => mfa.HasExplicitMfaSetupUrl ? mfa.MfaSetupUrl : null,
            static routes => routes?.SetupPageName,
            destinationName: "MFA setup",
            optionName: nameof(MfaRedirectionConfig.MfaSetupUrl));
        await signInManager.SignInForMfaSetupAsync(user, timeProvider);
        return redirect;
    }

    /// <summary>
    /// Signs in the user with a short-lived restricted MFA challenge cookie and redirects to the two-factor verification page.
    /// Uses <paramref name="challengePageName"/> when provided; otherwise resolves the configured or discovered challenge destination from <see cref="DrnPageOptions"/>.
    /// </summary>
    public static async Task<IActionResult> RedirectToMfaChallengeAsync<TUser>(
        this PageModel pageModel,
        SignInManager<TUser> signInManager,
        TUser user,
        TimeProvider timeProvider,
        string? challengePageName = null,
        string? returnUrl = null,
        bool rememberMe = false) where TUser : class
    {
        ArgumentNullException.ThrowIfNull(pageModel);
        ArgumentNullException.ThrowIfNull(signInManager);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (challengePageName != null)
            ArgumentException.ThrowIfNullOrWhiteSpace(challengePageName);

        var safeReturnUrl = RedirectHttpResult.IsLocalUrl(returnUrl) ? returnUrl : string.Empty;
        var redirect = RedirectToMfaDestination(
            pageModel,
            challengePageName,
            static mfa => mfa.HasExplicitMfaLoginUrl ? mfa.MfaLoginUrl : null,
            static routes => routes?.ChallengePageName,
            destinationName: "MFA challenge",
            optionName: nameof(MfaRedirectionConfig.MfaLoginUrl),
            challengeQuery: new ChallengeQuery(safeReturnUrl, rememberMe));
        await signInManager.SignInForMfaChallengeAsync(user, timeProvider);
        return redirect;
    }

    internal static string ResolveDiscoveredPageName(
        PageModel pageModel,
        Func<MfaPageRoutes?, string?> selector,
        string propertyName,
        string requirement)
    {
        var routes = pageModel.HttpContext?.RequestServices?.GetService<IOptions<DrnPageOptions>>()?.Value.MfaRedirection.DiscoveredRoutes;
        var discovered = selector(routes);
        if (string.IsNullOrEmpty(discovered))
            ScopeContext.Problem.Configuration(
                $"Unable to resolve {propertyName}. Override {propertyName} on '{pageModel.GetType().Name}' or map a unique page {requirement}.");

        return discovered;
    }

    private readonly record struct ChallengeQuery(string ReturnUrl, bool RememberMe);

    private static RedirectToPageResult RedirectToMfaPage(PageModel pageModel, string pageName, ChallengeQuery? challenge)
    {
        var redirect = pageModel.RedirectToPage(pageName);
        if (challenge is { } query)
            redirect.RouteValues = new()
            {
                [nameof(query.ReturnUrl)] = query.ReturnUrl,
                [nameof(query.RememberMe)] = query.RememberMe
            };
        return redirect;
    }

    private static IActionResult RedirectToMfaDestination(
        PageModel pageModel,
        string? pageName,
        Func<MfaRedirectionConfig, string?> explicitUrlSelector,
        Func<MfaPageRoutes?, string?> discoveredPageSelector,
        string destinationName,
        string optionName,
        ChallengeQuery? challengeQuery = null)
    {
        if (pageName != null)
            return RedirectToMfaPage(pageModel, pageName, challengeQuery);

        var mfa = pageModel.HttpContext?.RequestServices?.GetService<IOptions<DrnPageOptions>>()?.Value.MfaRedirection;
        if (mfa != null && explicitUrlSelector(mfa) is { } explicitUrl)
        {
            if (ApplicationUrlExtensions.GetApplicationPath(explicitUrl) == null || ContainsControlCharacter(explicitUrl))
                ScopeContext.Problem.Configuration($"Configured MfaRedirection.{optionName} must be a local application URL.");

            var destination = pageModel.Request.ApplicationUrl(explicitUrl);
            if (challengeQuery is { } query)
                destination = ApplyChallengeQuery(destination, query);

            return pageModel.LocalRedirect(destination);
        }

        var discovered = discoveredPageSelector(mfa?.DiscoveredRoutes);
        if (string.IsNullOrEmpty(discovered))
            ScopeContext.Problem.Configuration(
                $"Unable to resolve the {destinationName} page. Supply a Razor page name or configure MfaRedirection.{optionName} in ConfigurePages.");

        return RedirectToMfaPage(pageModel, discovered, challengeQuery);
    }

    private static string ApplyChallengeQuery(string destination, ChallengeQuery query)
    {
        var hashIndex = destination.IndexOf('#');
        var baseAndQuery = hashIndex >= 0 ? destination[..hashIndex] : destination;
        var fragment = hashIndex >= 0 ? destination[hashIndex..] : string.Empty;
        var queryIndex = baseAndQuery.IndexOf('?');
        if (queryIndex >= 0)
        {
            // Keep unrelated parameters in their original order and encoding.
            var parts = baseAndQuery[(queryIndex + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries);
            var retained = string.Join('&', parts.Where(IsHostParameter));
            baseAndQuery = baseAndQuery[..queryIndex];
            if (retained.Length != 0) baseAndQuery += "?" + retained;
        }
        KeyValuePair<string, string?>[] parameters =
        [
            new(nameof(query.ReturnUrl), query.ReturnUrl),
            new(nameof(query.RememberMe), query.RememberMe ? "True" : "False")
        ];
        return QueryHelpers.AddQueryString(baseAndQuery, parameters) + fragment;
    }

    private static bool IsHostParameter(string parameter)
    {
        var separator = parameter.IndexOf('=');
        var name = WebUtility.UrlDecode(separator < 0 ? parameter : parameter[..separator]);
        return !string.Equals(name, nameof(ChallengeQuery.ReturnUrl), StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(name, nameof(ChallengeQuery.RememberMe), StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsControlCharacter(string value) => value.Any(char.IsControl);
}
