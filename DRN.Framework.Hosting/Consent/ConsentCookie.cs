using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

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
    // Cookie policy compares the browser's PascalCase JSON byte for byte. DRN's web defaults use camelCase.
    private static readonly JsonSerializerOptions CookieJson = new(JsonSerializerDefaults.Strict);
    private static readonly ConsentCookieValues NoPreferences = new();
    public static readonly string DefaultValue = JsonSerializer.Serialize(ConsentCookieValues.Default, CookieJson);
    internal static readonly string EncodedDefaultValue = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(DefaultValue));

    public ConsentCookie(string name, string? cookieString)
    {
        Name = name;
        if (string.IsNullOrEmpty(cookieString))
            return;

        if (cookieString == EncodedDefaultValue)
        {
            ConsentString = DefaultValue;
            Values = ConsentCookieValues.Default;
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
