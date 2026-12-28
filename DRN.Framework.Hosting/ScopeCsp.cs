using DRN.Framework.Hosting.Endpoints;

namespace DRN.Framework.Hosting;

/// <summary>Keep the default nonce policy unless this response needs an exception. Select it before writing the body.</summary>
public readonly struct ScopeCsp
{
    private readonly HttpContext _context;

    internal ScopeCsp(HttpContext context) => _context = context;

    /// <summary>Use an application-controlled name from ConfigureCspPolicies. Unknown names keep the default policy.</summary>
    public void Use(string name) => CspFor.Use(_context, name);

    /// <summary>Allow same-origin external scripts. Inline scripts, including those with nonce attributes, are blocked.</summary>
    public void UseSelf() => CspFor.UseSelf(_context);

    /// <summary>Allow same-origin and inline scripts only where this exception is required.</summary>
    public void UseInline() => CspFor.UseInline(_context);
}
