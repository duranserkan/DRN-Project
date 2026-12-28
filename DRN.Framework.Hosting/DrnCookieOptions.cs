using DRN.Framework.SharedKernel;

namespace DRN.Framework.Hosting;

/// <summary>Optional cookie definitions for this host. Unregistered purposes use secure session defaults.</summary>
public sealed class DrnCookieOptions
{
    private readonly IAppSettings _settings;

    internal DrnCookieOptions(IAppSettings settings) => _settings = settings;

    // ASP.NET Core treats cookie names as case-insensitive during request lookup and pending deletion.
    internal Dictionary<string, AppCookie> Cookies { get; } = [with(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Register a frequently used purpose or customize its defaults once at startup.</summary>
    public void Add(string purpose, Action<CookieOptions>? configure = null)
    {
        if (Cookies.TryGetValue(purpose, out var existing))
            throw ExceptionFor.Configuration($"ConfigureCookies already defines '{existing.Purpose}'. Cookie purpose '{purpose}' must be unique ignoring case.");

        Cookies.Add(purpose, new AppCookie(_settings, purpose, configure));
    }
}
