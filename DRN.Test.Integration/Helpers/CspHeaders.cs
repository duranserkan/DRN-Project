using Microsoft.Net.Http.Headers;

namespace DRN.Test.Integration.Helpers;

internal static class CspHeaders
{
    internal static string CspHeader(this HttpResponseMessage response) =>
        response.Headers.GetValues(HeaderNames.ContentSecurityPolicy).Single();

    internal static string[] CspDirectives(this HttpResponseMessage response) =>
        response.CspHeader().Split(';', StringSplitOptions.TrimEntries);

    internal static string ScriptSource(this HttpResponseMessage response) =>
        response.CspDirectives().Single(value => value.StartsWith("script-src ", StringComparison.Ordinal));
}
