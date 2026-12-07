namespace DRN.Framework.Hosting.Extensions;

public static class ApplicationUrlExtensions
{
    /// <summary>
    /// Resolves an application-owned /path, ~/path, or application root (~) against the processed request PathBase.
    /// Pass route paths, not already-resolved browser URLs. External and relative URLs are unchanged.
    /// </summary>
    public static string ApplicationUrl(this HttpRequest request, string path)
    {
        var resolved = path;
        if (path == "~")
            resolved = "/";
        else if (path.StartsWith("~/", StringComparison.Ordinal))
            resolved = path[1..];

        if (!resolved.StartsWith('/') || resolved.StartsWith("//", StringComparison.Ordinal) || resolved.StartsWith("/\\", StringComparison.Ordinal))
            return path;

        return request.PathBase.ToUriComponent().TrimEnd('/') + resolved;
    }
}
