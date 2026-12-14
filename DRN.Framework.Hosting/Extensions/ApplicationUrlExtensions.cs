namespace DRN.Framework.Hosting.Extensions;

public static class ApplicationUrlExtensions
{
    internal static bool HasAllowedOrigin(this HttpRequest request, string? fetchSite, string? origin) =>
        (fetchSite == null || fetchSite == "same-origin") &&
        (origin == null || string.Equals(origin, $"{request.Scheme}://{request.Host.ToUriComponent()}", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Resolves an application-owned /path, ~/path, or application root (~) against the processed request PathBase.
    /// Pass route paths, not already-resolved browser URLs. External and relative URLs are unchanged.
    /// </summary>
    public static string ApplicationUrl(this HttpRequest request, string path)
    {
        var resolved = ResolveApplicationUrl(path);
        return resolved == null ? path : request.PathBase.ToUriComponent().TrimEnd('/') + resolved;
    }

    internal static string? GetApplicationPath(string? url)
    {
        if (url == null || ResolveApplicationUrl(url) is not { } resolved)
            return null;

        var suffix = resolved.AsSpan().IndexOfAny('?', '#');
        return PathString.FromUriComponent(suffix < 0 ? resolved : resolved[..suffix]).Value;
    }

    private static string? ResolveApplicationUrl(string path)
    {
        var resolved = path;
        if (path == "~")
            resolved = "/";
        else if (path.StartsWith("~/", StringComparison.Ordinal))
            resolved = path[1..];

        if (!resolved.StartsWith('/') || resolved.StartsWith("//", StringComparison.Ordinal) || resolved.StartsWith("/\\", StringComparison.Ordinal))
            return null;

        return resolved;
    }
}
