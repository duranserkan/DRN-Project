using System.Collections.Frozen;
using DRN.Framework.SharedKernel;

namespace DRN.Framework.Hosting;

internal sealed class AppCookieRegistry
{
    private readonly FrozenDictionary<string, AppCookie> _registered;
    internal IAppSettings Settings { get; }

    internal AppCookieRegistry(IAppSettings settings, Action<DrnCookieOptions> configure)
    {
        Settings = settings;
        var options = new DrnCookieOptions(settings);
        configure(options);
        _registered = options.Cookies.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    internal AppCookie? Find(string purpose)
    {
        if (!_registered.TryGetValue(purpose, out var cookie))
            return null;
        if (cookie.Purpose != purpose)
            throw ExceptionFor.Configuration($"Use the exact registered cookie purpose '{cookie.Purpose}' instead of '{purpose}'.");

        return cookie;
    }
}
