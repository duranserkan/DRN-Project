using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using DRN.Framework.SharedKernel.Attributes;

namespace DRN.Framework.Testing.Providers;

/// <summary>Reads standard Razor forms and posts URL-encoded fields with ASP.NET Core's default antiforgery token.</summary>
public sealed partial class RazorPageForm
{
    private const string TokenName = "__RequestVerificationToken";
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline;

    private RazorPageForm(Match form)
    {
        Attributes = form.Groups["attributes"].Value;
        Body = form.Groups["body"].Value;
    }

    [Sensitive] public string Attributes { get; }
    [Sensitive] public string Body { get; }
    public override string ToString() => nameof(RazorPageForm);

    /// <summary>Selects the only form containing an exact marker in its body. Both fragments can contain secrets.</summary>
    public static RazorPageForm ReadForm(string html, string marker)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(marker);
        var form = FormPattern().Matches(html).Single(match => match.Groups["body"].ValueSpan.Contains(marker, StringComparison.Ordinal));
        return new RazorPageForm(form);
    }

    /// <summary>Reads the first default hidden antiforgery input. Pass a selected form's body for a specific form.</summary>
    public static string ReadAntiforgeryToken(string html)
    {
        foreach (Match input in InputPattern().Matches(html))
        {
            var attributes = input.Groups["attributes"].Value;
            if (!attributes.Contains(TokenName, StringComparison.Ordinal)) continue;

            var hidden = false;
            var named = false;
            string? value = null;
            foreach (Match attribute in AttributePattern().Matches(attributes))
            {
                var key = attribute.Groups["key"].ValueSpan;
                var content = attribute.Groups["content"];
                if (key.Equals("name", StringComparison.OrdinalIgnoreCase))
                    named = content.ValueSpan.SequenceEqual(TokenName);
                else if (key.Equals("type", StringComparison.OrdinalIgnoreCase))
                    hidden = content.ValueSpan.Equals("hidden", StringComparison.OrdinalIgnoreCase);
                else if (key.Equals("value", StringComparison.OrdinalIgnoreCase))
                    value = WebUtility.HtmlDecode(content.Value);
            }

            if (!hidden || !named) continue;
            if (string.IsNullOrWhiteSpace(value)) break;
            return value;
        }

        throw new InvalidOperationException("Expected a hidden antiforgery input with a nonempty value.");
    }

    /// <summary>Fetches the page using the same cookie-aware client as the subsequent submission.</summary>
    public static async Task<string> GetAntiforgeryTokenAsync(HttpClient client, string path,
        Action<HttpRequestHeaders>? configureHeaders = null, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, PageUri(client, path));
        configureHeaders?.Invoke(request.Headers);
        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Antiforgery GET returned HTTP {(int)response.StatusCode}.");
        return ReadAntiforgeryToken(await response.Content.ReadAsStringAsync(cancellationToken));
    }

    /// <summary>Gets a token from the same path unless supplied. The caller owns the POST response.</summary>
    public static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path,
        IEnumerable<KeyValuePair<string, string>> fields, string? antiforgeryToken = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var target = PageUri(client, path);
        antiforgeryToken ??= await GetAntiforgeryTokenAsync(client, path, cancellationToken: cancellationToken);
        var values = fields.Where(static field => !field.Key.Equals(TokenName, StringComparison.OrdinalIgnoreCase))
            .Append(new KeyValuePair<string, string>(TokenName, antiforgeryToken));
        using var form = new FormUrlEncodedContent(values);
        return await client.PostAsync(target, form, cancellationToken);
    }

    private static Uri PageUri(HttpClient client, string path)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (client.BaseAddress is not { } origin || !Uri.TryCreate(origin, path, out var target) ||
            target.Scheme != origin.Scheme || target.Authority != origin.Authority || target.UserInfo.Length != 0)
            throw new ArgumentException("Use a page on the client's base origin.", nameof(path));
        return target;
    }

    private const string AttributeText = """(?:[^>"']|"[^"]*"|'[^']*')*""";
    private const string OptionalAttributes = @"(?:\s" + AttributeText + ")?";

    // Match the requested tag first. Consume other start tags whole so quoted markup stays inside its attribute.
    private const string SkippedMarkup = @"<!--.*?-->|<textarea" + OptionalAttributes + @">.*?</textarea\s*>|<[a-z][^\s<>]*\s" + AttributeText + ">";
    private const string FormBody = @"(?<body>(?>" + SkippedMarkup + @"|[^<]+|<)*?)";

    [GeneratedRegex(@"<form(?<attributes>" + OptionalAttributes + @")>" + FormBody + @"</form\s*>|" + SkippedMarkup, Options, 1000)]
    private static partial Regex FormPattern();

    [GeneratedRegex(@"<input\s(?<attributes>" + AttributeText + @")>|" + SkippedMarkup, Options, 1000)]
    private static partial Regex InputPattern();

    [GeneratedRegex("""(?<key>[^\s=/>]+)\s*=\s*(?:"(?<content>[^"]*)"|'(?<content>[^']*)'|(?<content>[^\s>]+))""", Options, 1000)]
    private static partial Regex AttributePattern();
}
