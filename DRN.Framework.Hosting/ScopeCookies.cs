using DRN.Framework.Utils.Scope;

namespace DRN.Framework.Hosting;

/// <summary>Application cookies for one request. Unregistered purposes use session defaults.</summary>
public readonly struct ScopeCookies
{
    private readonly HttpContext _context;
    private readonly IAppSettings _settings;
    private readonly AppCookieRegistry? _registry;

    internal ScopeCookies(HttpContext context, AppCookieRegistry? registry)
    {
        _context = context;
        _settings = registry?.Settings ?? ScopeContext.Settings;
        _registry = registry;
    }

    /// <summary>Whether cookie policy permits nonessential writes. Append enforces this automatically.</summary>
    public bool CanTrack => AppCookie.CanTrack(_context);

    /// <summary>Read the untrusted incoming value, or null if absent. Pending response changes are not visible.</summary>
    public string? Get(string purpose)
    {
        var name = _registry?.Find(purpose)?.Name ?? AppCookie.GetName(_settings, purpose);
        return _context.Request.Cookies[name];
    }

    /// <summary>Write a session cookie with secure defaults unless the host configured this purpose.</summary>
    public void Append(string purpose, string value) => Resolve(purpose).Append(_context, value);

    /// <summary>Expire the cookie in its original scope even if consent has been withdrawn.</summary>
    public void Delete(string purpose) => Resolve(purpose).Delete(_context);

    private AppCookie Resolve(string purpose) => _registry?.Find(purpose) ?? new AppCookie(_settings, purpose);
}
