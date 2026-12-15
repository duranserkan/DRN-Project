using System.Collections.Frozen;
using DRN.Framework.Hosting.Extensions;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Middlewares.ApiErrors;
using DRN.Framework.SharedKernel;
using DRN.Framework.Utils.Auth.MFA;
using Flurl;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Middlewares;

public class MfaRedirectionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly string _mfaSetupUrl = string.Empty;
    private readonly string _mfaLoginUrl = string.Empty;
    private readonly string? _mfaSetupPath;
    private readonly string? _mfaLoginPath;
    private readonly string _loginUrl = string.Empty;
    private readonly FrozenSet<string> _redirectPaths = FrozenSet<string>.Empty;

    public MfaRedirectionMiddleware(RequestDelegate next, IOptions<DrnPageOptions> options)
    {
        _next = next;
        var pages = options.Value;
        var redirection = pages.MfaRedirection;
        if (!redirection.Enabled) return;

        if (!redirection.HasMfaDestinations)
            throw ExceptionFor.Configuration(MfaRedirectionConfig.MissingDestinationsMessage);
        if (!redirection.HasAccountPaths)
            throw ExceptionFor.Configuration(MfaRedirectionConfig.MissingPathsMessage);
        _mfaSetupUrl = redirection.MfaSetupUrl;
        _mfaLoginUrl = redirection.MfaLoginUrl;
        _mfaSetupPath = ApplicationUrlExtensions.GetApplicationPath(_mfaSetupUrl);
        _mfaLoginPath = ApplicationUrlExtensions.GetApplicationPath(_mfaLoginUrl);
        _loginUrl = redirection.LoginUrl;
        _redirectPaths = redirection.GetRedirectPaths(pages.AppPages).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    public async Task InvokeAsync(HttpContext httpContext)
    {
        var requestPath = httpContext.Request.Path.Value;
        if (requestPath == null || !_redirectPaths.Contains(requestPath) ||
            httpContext.GetEndpoint() is not { } endpoint || DrnApiEndpointMetadata.IsApi(endpoint.Metadata))
        {
            await _next(httpContext);
            return;
        }

        var policy = await MfaPolicyProof.ResolvePolicyAsync(httpContext);
        if (policy == null)
        {
            await _next(httpContext);
            return;
        }

        // Browser navigation must use the same selected user as authorization, not the default cookie snapshot.
        await httpContext.RequestServices.GetRequiredService<IPolicyEvaluator>().AuthenticateAsync(policy, httpContext);
        var user = httpContext.User;
        var config = httpContext.RequestServices.GetService<AuthenticationClaimConfig>() ?? AuthenticationClaimConfig.Default;
        var exemptions = httpContext.RequestServices.GetService<MfaExemptionOptions>() ?? MfaExemptionOptions.Empty;
        if (MfaPolicyProof.IsSatisfied(httpContext, user, config, exemptions))
        {
            await _next(httpContext);
            return;
        }

        var isChallengePath = string.Equals(requestPath, _mfaLoginPath, StringComparison.OrdinalIgnoreCase);
        if (MfaPrincipal.HasState(user, MfaClaimValues.MfaInProgress))
        {
            await ContinueOrRedirectAsync(httpContext, isChallengePath, _mfaLoginUrl);
            return;
        }

        var isSetupPath = string.Equals(requestPath, _mfaSetupPath, StringComparison.OrdinalIgnoreCase);
        if (MfaPrincipal.HasState(user, MfaClaimValues.MfaSetupRequired))
        {
            await ContinueOrRedirectAsync(httpContext, isSetupPath, _mfaSetupUrl);
            return;
        }

        // Pending policies are also exempt. Handle their restricted credentials above first.
        var authenticated = user.Identities.Any(identity => identity.IsAuthenticated);
        if (authenticated && MfaAuthorization.IsPolicyMfaExempt(policy))
        {
            await _next(httpContext);
            return;
        }

        if (authenticated || isChallengePath || isSetupPath)
        {
            httpContext.Response.Redirect(httpContext.Request.ApplicationUrl(_loginUrl));
            return;
        }

        await _next(httpContext);

        RedirectToLoginIfNotAuthorized(httpContext);
    }

    private Task ContinueOrRedirectAsync(HttpContext httpContext, bool atDestination, string destination)
    {
        if (atDestination) return _next(httpContext);
        httpContext.Response.Redirect(httpContext.Request.ApplicationUrl(destination));
        return Task.CompletedTask;
    }

    private void RedirectToLoginIfNotAuthorized(HttpContext httpContext)
    {
        var requestPath = httpContext.Request.Path.Value;
        if (httpContext.Response.HasStarted || httpContext.RequestAborted.IsCancellationRequested ||
            httpContext.Response.StatusCode != StatusCodes.Status401Unauthorized || requestPath == null || !_redirectPaths.Contains(requestPath))
            return;

        var request = httpContext.Request;
        var returnUrl = request.PathBase.Add(request.Path).ToUriComponent() + request.QueryString.ToUriComponent();
        var redirectionUrl = new Url(request.ApplicationUrl(_loginUrl))
            .SetQueryParam(DrnRedirection.ReturnUrl, returnUrl);
        httpContext.Response.Redirect(redirectionUrl.ToString());
    }
}

public static class DrnRedirection
{
    public const string ReturnUrl = nameof(ReturnUrl);
}

/// <summary>Trusted destinations for optional browser navigation during MFA.</summary>
public sealed class MfaRedirectionConfig
{
    internal const string MissingDestinationsMessage =
        "MFA navigation requires MfaRedirection.MfaSetupUrl and MfaRedirection.MfaLoginUrl. Set any destination without a unique static page route in ConfigurePages.";
    internal const string MissingPathsMessage =
        "MfaRedirection requires LoginUrl and LogoutUrl. Supply them explicitly or configure the Identity.Application cookie paths.";

    private string? _mfaSetupUrl;
    private string? _mfaLoginUrl;

    internal Lazy<(string? Login, string? Logout)>? CookiePaths { get; set; }
    internal MfaPageRoutes? DiscoveredRoutes { get; set; }
    internal bool HasExplicitMfaSetupUrl => _mfaSetupUrl != null;
    internal bool HasExplicitMfaLoginUrl => _mfaLoginUrl != null;

    /// <summary>Enable redirects for selected, matched browser paths. Known API endpoints keep their HTTP challenges. Defaults to false.</summary>
    public bool Enabled { get; set; }

    /// <summary>Enrollment destination. Null infers a linkable static GET route for EnableAuthenticatorPageModel&lt;TUser&gt; with no competing literal GET endpoint.</summary>
    public string? MfaSetupUrl { get => _mfaSetupUrl ?? DiscoveredRoutes?.Setup; set => _mfaSetupUrl = value; }

    /// <summary>Challenge destination. Null infers a linkable static GET route for LoginWith2FaPageModel&lt;TUser&gt; with no competing literal GET endpoint.</summary>
    public string? MfaLoginUrl { get => _mfaLoginUrl ?? DiscoveredRoutes?.Challenge; set => _mfaLoginUrl = value; }

    /// <summary>Sign-in destination. Null uses the Identity application cookie's LoginPath.</summary>
    public string? LoginUrl { get => field ?? CookiePaths?.Value.Login; set; }

    /// <summary>Sign-out path excluded from redirects. Null uses the Identity application cookie's LogoutPath.</summary>
    public string? LogoutUrl { get => field ?? CookiePaths?.Value.Logout; set; }

    [MemberNotNullWhen(true, nameof(MfaSetupUrl), nameof(MfaLoginUrl))]
    internal bool HasMfaDestinations => !string.IsNullOrWhiteSpace(MfaSetupUrl) && !string.IsNullOrWhiteSpace(MfaLoginUrl);

    [MemberNotNullWhen(true, nameof(LoginUrl), nameof(LogoutUrl))]
    internal bool HasAccountPaths => !string.IsNullOrWhiteSpace(LoginUrl) && !string.IsNullOrWhiteSpace(LogoutUrl);

    internal IEnumerable<string> GetRedirectPaths(IEnumerable<string> appPages)
    {
        var login = ApplicationUrlExtensions.GetApplicationPath(LoginUrl);
        var logout = ApplicationUrlExtensions.GetApplicationPath(LogoutUrl);
        foreach (var page in appPages)
        {
            var path = ApplicationUrlExtensions.GetApplicationPath(page);
            if (path != null && !path.Equals(login, StringComparison.OrdinalIgnoreCase) && !path.Equals(logout, StringComparison.OrdinalIgnoreCase))
                yield return path;
        }
    }
}

internal sealed class MfaPageRoutes
{
    internal string? Setup { get; set; }
    internal string? Challenge { get; set; }
    internal string? SetupPageName { get; set; }
    internal string? ChallengePageName { get; set; }
    internal string? LoginPageName { get; set; }
    internal string? LogoutPageName { get; set; }
}
