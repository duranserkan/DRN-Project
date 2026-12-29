using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using DRN.Framework.Hosting.Extensions;
using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.Http.Features;

namespace DRN.Framework.Hosting;

// Member names are part of the cookie names already stored by browsers.
internal enum DrnCookiePurpose
{
    Identity,
    Challenge,
    RememberClient,
    Antiforgery,
    CookieConsent,
    Culture
}

/// <summary>A reusable application cookie with one name and scope for reads, writes and deletion.</summary>
public sealed class AppCookie
{
    private static readonly FrozenSet<string> ReservedPurposes = Enum.GetNames<DrnCookiePurpose>().ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    // Only copies leave the definition. Cookie policy may change options on each response.
    [SuppressMessage("SonarQube", "S2092", Justification = "Development permits local HTTP. CreateOptions sets Secure on every HTTPS write and deletion.")]
    private static readonly CookieOptions DevelopmentDefaults = new() { HttpOnly = true, SameSite = SameSiteMode.Strict };

    [SuppressMessage("SonarQube", "S3330", Justification = "The CookieOptions copy constructor preserves HttpOnly = true from DevelopmentDefaults.")]
    private static readonly CookieOptions SecureDefaults = new(DevelopmentDefaults) { Secure = true };
    private readonly CookieOptions _options;

    internal string Purpose { get; }
    internal string Name { get; }

    /// <summary>Choose a distinct application purpose and optionally customize the nonessential, HttpOnly session cookie.</summary>
    /// <exception cref="ConfigurationException">The purpose is reserved by DRN or the configured path does not start with a slash.</exception>
    [SuppressMessage("SonarQube", "S2092", Justification = "Both copies enforce Secure outside Development. SameSite=None and HTTPS also force Secure before emission.")]
    [SuppressMessage("SonarQube", "S3330", Justification = "Both defaults enable HttpOnly. The configured copy preserves an explicit opt-out for script-readable preferences.")]
    public AppCookie(IAppSettings settings, string purpose, Action<CookieOptions>? configure = null)
    {
        Name = GetName(settings, purpose);
        Purpose = purpose;
        var defaults = settings.IsDevelopmentEnvironment ? DevelopmentDefaults : SecureDefaults;
        if (configure == null)
        {
            _options = defaults;
            return;
        }

        var options = new CookieOptions(defaults);
        configure(options);
        if (options.Path?.StartsWith('/') != true)
            throw ExceptionFor.Configuration("Choose a cookie path starting with / so writes and deletions use the same scope.");

        // Keep the configured scope independent of any options retained by the caller.
        _options = new CookieOptions(options)
        {
            Secure = defaults.Secure || options.Secure || options.SameSite == SameSiteMode.None
        };
    }

    internal static string GetName(IAppSettings settings, string purpose)
    {
        if (ReservedPurposes.Contains(purpose))
            throw ExceptionFor.Configuration($"Cookie purpose '{purpose}' is reserved by DRN. Choose a distinct application purpose.");

        return settings.GetCookieName(purpose);
    }

    internal static bool CanTrack(HttpContext context) => context.Features.Get<ITrackingConsentFeature>()?.CanTrack == true;

    /// <summary>Read the untrusted request value, or null if absent.</summary>
    public string? Get(HttpContext context) => context.Request.Cookies[Name];

    /// <summary>Write a string through cookie policy. Nonessential writes require permission to track.</summary>
    public void Append(HttpContext context, string value)
    {
        if (!_options.IsEssential && !CanTrack(context))
            return;

        context.Response.Cookies.Append(Name, value, CreateOptions(context));
    }

    /// <summary>Expire the cookie in its configured scope, including after consent is withdrawn.</summary>
    public void Delete(HttpContext context) => context.Response.Cookies.Delete(Name, CreateOptions(context));

    [SuppressMessage("SonarQube", "S2092", Justification = "Only HTTP in Development may omit Secure. HTTPS always sets it and cannot weaken the configured policy.")]
    [SuppressMessage("SonarQube", "S3330", Justification = "The copy preserves the cookie's HttpOnly setting, which defaults to true unless the host opts out.")]
    private CookieOptions CreateOptions(HttpContext context) => new(_options)
    {
        Secure = _options.Secure || context.Request.IsHttps
    };
}
