using System.Buffers;

namespace DRN.Framework.Hosting.Extensions;

public static class ApplicationUrlExtensions
{
    private static readonly SearchValues<char> InvalidOriginAuthorityChars = SearchValues.Create("/\\?#@%");

    internal static bool HasAllowedOrigin(this HttpRequest request) =>
        request.HasAllowedOrigin(GetSingleHeader(request.Headers, "Sec-Fetch-Site"), GetSingleHeader(request.Headers, "Origin"));

    internal static bool HasAllowedOrigin(this HttpRequest request, string? fetchSite, string? origin)
    {
        if (fetchSite != null && !string.Equals(fetchSite, "same-origin", StringComparison.Ordinal))
            return false;

        if (origin == null)
            return true;

        if (!request.Host.HasValue)
            return false;

        return TryParseOrigin(origin, out var originUri) &&
               TryParseOrigin($"{request.Scheme}://{request.Host.ToUriComponent()}", out var requestUri) &&
               string.Equals(originUri.Scheme, requestUri.Scheme, StringComparison.OrdinalIgnoreCase) &&
               originUri.HostNameType == requestUri.HostNameType &&
               string.Equals(originUri.IdnHost, requestUri.IdnHost, StringComparison.OrdinalIgnoreCase) &&
               originUri.Port == requestUri.Port;
    }

    private static string? GetSingleHeader(IHeaderDictionary headers, string name)
    {
        if (!headers.TryGetValue(name, out var values)) return null;
        return values is [string value] ? value : string.Empty;
    }

    private static bool TryParseOrigin(string value, [NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        var separator = value.IndexOf("://", StringComparison.Ordinal);
        if (separator <= 0)
            return false;

        var scheme = value.AsSpan(0, separator);
        if (!scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
            !scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            return false;

        var authority = value.AsSpan(separator + 3);
        if (!IsValidOriginAuthority(authority))
            return false;

        if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed) ||
            parsed.HostNameType is UriHostNameType.Unknown or UriHostNameType.Basic)
            return false;

        uri = parsed;
        return true;
    }

    private static bool IsValidOriginAuthority(ReadOnlySpan<char> authority)
    {
        if (authority.IsEmpty || authority.IndexOfAny(InvalidOriginAuthorityChars) >= 0)
            return false;

        foreach (var ch in authority)
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
                return false;

        return HasValidPort(authority);
    }

    private static bool HasValidPort(ReadOnlySpan<char> authority)
    {
        int portStart;
        if (authority[0] == '[')
        {
            var close = authority.IndexOf(']');
            if (close <= 1)
                return false;
            if (close + 1 == authority.Length)
                return true;
            if (authority[close + 1] != ':')
                return false;
            portStart = close + 2;
        }
        else
        {
            var colon = authority.IndexOf(':');
            if (colon < 0)
                return true;
            if (colon == 0)
                return false;
            portStart = colon + 1;
        }

        var port = authority[portStart..];
        return !port.IsEmpty && port[0] != '0' && !port.ContainsAnyExceptInRange('0', '9');
    }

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

    internal static string? ResolveApplicationUrl(string path)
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
