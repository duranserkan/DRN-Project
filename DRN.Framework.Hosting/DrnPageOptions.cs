using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.SharedKernel.Attributes;

namespace DRN.Framework.Hosting;

/// <summary>Application-owned browser pages and navigation. All customizations are optional.</summary>
public class DrnPageOptions
{
    internal RazorPageSelection BadRequest { get; private set; } = new();
    internal RazorPageSelection ServerError { get; private set; } = new();
    internal RazorPageSelection NotFound { get; private set; } = new();
    internal RazorPageSelection TooManyRequests { get; private set; } = new();

    // Options can be resolved before endpoint mapping. Share only unconfigured defaults across this host's options.
    internal void UseDefaults(DrnPageOptions defaults)
    {
        if (!BadRequest.IsConfigured) BadRequest = defaults.BadRequest;
        if (!ServerError.IsConfigured) ServerError = defaults.ServerError;
        if (!NotFound.IsConfigured) NotFound = defaults.NotFound;
        if (!TooManyRequests.IsConfigured) TooManyRequests = defaults.TooManyRequests;
        if (!Confirmation.Result.IsConfigured) Confirmation.Result = defaults.Confirmation.Result;
        MfaRedirection.DiscoveredRoutes = defaults.MfaRedirection.DiscoveredRoutes;
    }

    /// <summary>
    /// Exact request paths eligible for MFA navigation. The default uses generated Razor identities and authored shortcuts.
    /// Replace the collection when routes differ, including Areas and aliases. Omit PathBase, query and fragment.
    /// </summary>
    public IReadOnlyCollection<string> AppPages { get; set; } = [];

    /// <summary>
    /// Icon for Swagger UI and layouts. Omit the deployment prefix.
    /// Both <c>~/images/icon.svg</c> and <c>/images/icon.svg</c> read back as <c>/images/icon.svg</c>.
    /// Null leaves the icon unset.
    /// </summary>
    public string? FaviconUrl
    {
        get;
        set => field = value?.StartsWith("~/", StringComparison.Ordinal) == true ? value[1..] : value;
    }

    /// <summary>Browser responses for email confirmation when DRN confirmation services are registered.</summary>
    public ConfirmationPageOptions Confirmation { get; } = new();

    /// <summary>
    /// Set <see cref="MfaRedirectionConfig.Enabled"/> to enable navigation for <see cref="AppPages"/>.
    /// Discovering destinations leaves authorization and navigation unchanged.
    /// </summary>
    public MfaRedirectionConfig MfaRedirection { get; } = new();

    /// <summary>
    /// Razor page name under Pages, without the .cshtml extension.
    /// Defaults to the unique page using BadRequestPageModel or a subclass. Set null to disable it.
    /// </summary>
    public string? BadRequestPage
    {
        get => BadRequest.Name;
        set => BadRequest = new(value);
    }

    /// <summary>
    /// Razor page name under Pages, without the .cshtml extension.
    /// Defaults to the unique page using ServerErrorPageModel or a subclass. Set null to disable it.
    /// </summary>
    public string? ServerErrorPage
    {
        get => ServerError.Name;
        set => ServerError = new(value);
    }

    /// <summary>
    /// Razor page name under Pages, without the .cshtml extension.
    /// Defaults to the unique page using NotFoundPageModel or a subclass. Set null to disable it.
    /// </summary>
    public string? NotFoundPage
    {
        get => NotFound.Name;
        set => NotFound = new(value);
    }

    /// <summary>
    /// Razor page name under Pages, without the .cshtml extension.
    /// Defaults to the unique page using TooManyRequestsPageModel or a subclass. Set null to disable it.
    /// </summary>
    public string? TooManyRequestsPage
    {
        get => TooManyRequests.Name;
        set => TooManyRequests = new(value);
    }

    internal static bool IsValidAppPage(string? path) =>
        path != null && path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal) &&
        !path.Any(c => char.IsControl(c) || c is '?' or '#' or '\\');

    internal static bool IsValidFaviconUrl(string? url) => url is null ||
        (url.StartsWith('/') && url.Length > 1 &&
         url.Split('/').Skip(1).All(segment => segment.Length > 0 && segment is not "." and not ".." &&
             segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')));

    internal static bool IsValidPageName(string? page) => page == null ||
        (page.StartsWith('/') && page.Length > 1 &&
         !page.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) &&
         !page.Contains('\\') && !page.Contains('?') && !page.Contains('#') &&
         page[1..].Split('/').All(segment =>
             !string.IsNullOrWhiteSpace(segment) && segment is not "." and not ".."));
}

/// <summary>Browser destinations for email confirmation. A local redirect takes precedence for its outcome.</summary>
public sealed class ConfirmationPageOptions
{
    internal RazorPageSelection Result { get; set; } = new();

    /// <summary>Optional Razor page for links in confirmation emails. Null keeps the controller endpoint.</summary>
    public string? FormPage { get; set; }

    /// <summary>Optional Razor page for password setup and recovery. Receives a protected, time-limited ticket.</summary>
    [Sensitive(false, Justification = "Public Razor page name for the password reset form.")]
    public string? ResetPasswordPage { get; set; }

    /// <summary>
    /// Razor page name under Pages, without .cshtml. DrnProgramBase discovers a unique
    /// <see cref="ConfirmationResultModel"/> or subclass when confirmation services are registered.
    /// Requires <c>IPageUtils</c>. Set null to disable the page.
    /// </summary>
    public string? ResultPage
    {
        get => Result.Name;
        set => Result = new(value);
    }

    /// <summary>Optional local redirect after successful confirmation.</summary>
    public string? SuccessRedirectUrl { get; set; }

    /// <summary>Optional local redirect after failed or malformed confirmation.</summary>
    public string? FailureRedirectUrl { get; set; }
}

internal sealed class RazorPageSelection
{
    internal RazorPageSelection() { }

    internal RazorPageSelection(string? name)
    {
        IsConfigured = true;
        Name = name;
    }

    internal bool IsConfigured { get; }
    internal string? Name { get; set; }
}
