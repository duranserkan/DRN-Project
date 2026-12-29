using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DRN.Framework.SharedKernel.Attributes;

namespace DRN.Framework.Hosting.Consent;

public class ConsentCookieValues
{
    public static readonly ConsentCookieValues Default = new() { AnalyticsConsent = true, MarketingConsent = true };

    public bool? AnalyticsConsent { get; init; }
    public bool? MarketingConsent { get; init; }

    [JsonIgnore]
    public bool UserResponded => AnalyticsConsent.HasValue || MarketingConsent.HasValue;
}

public class ConsentCookie
{
    // DRN replaces process-wide serializer defaults. The consent contract requires strict PascalCase JSON.
    private static readonly JsonSerializerOptions CookieJson = new(JsonSerializerDefaults.Strict);
    private static readonly ConsentCookieValues NoPreferences = new();
    private static readonly BrowserChoice FullGrant = Encode(ConsentCookieValues.Default);

    // Only the four exact browser encodings can be reused. Cookie policy grants tracking for FullGrant alone.
    private static readonly BrowserChoice[] BrowserChoices =
    [
        FullGrant,
        Encode(new() { AnalyticsConsent = false, MarketingConsent = false }),
        Encode(new() { AnalyticsConsent = true, MarketingConsent = false }),
        Encode(new() { AnalyticsConsent = false, MarketingConsent = true })
    ];

    public static readonly string DefaultValue = FullGrant.Json;
    internal static readonly string EncodedDefaultValue = FullGrant.Encoded;

    private readonly record struct BrowserChoice(ConsentCookieValues Values, string Json, [property: Sensitive(false)] string Encoded);

    private static BrowserChoice Encode(ConsentCookieValues values)
    {
        var json = JsonSerializer.Serialize(values, CookieJson);
        return new(values, json, Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json)));
    }

    public ConsentCookie(string name, string? cookieString)
    {
        Name = name;
        if (string.IsNullOrEmpty(cookieString))
            return;

        foreach (var choice in BrowserChoices)
        {
            if (cookieString != choice.Encoded) continue;
            ConsentString = choice.Json;
            Values = choice.Values;
            return;
        }

        try
        {
            var json = Base64Url.DecodeFromChars(cookieString);
            if (JsonSerializer.Deserialize<ConsentCookieValues>(json, CookieJson) is { } values)
            {
                ConsentString = Encoding.UTF8.GetString(json);
                Values = values;
            }
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            // Malformed browser input conveys no consent.
        }
    }

    public string Name { get; }
    public string ConsentString { get; } = string.Empty;

    public ConsentCookieValues Values { get; } = NoPreferences;
    public bool UserResponded => Values.UserResponded;
}
