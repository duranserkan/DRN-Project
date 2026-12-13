namespace Sample.Hosted.Helpers;

public static partial class Get
{
    public static SamplePageFor Page => SamplePageFor.PageCollection;
    public static SampleEndpointFor Endpoint => SampleEndpointFor.EndpointCollection;
    public static PackageVersions PackageVersions => PackageVersions.Instance;

    // Keep the full Get API discoverable here. Each group defines its members in its own file.
    public static partial class Route;
    public static partial class Policy;
    public static partial class Csp;

    public static partial class Role;
    public static partial class Claim;
    public static partial class RateLimit;

    public static partial class TempDataKeys;
    public static partial class ViewDataKeys;
    public static partial class SubNavigation;
    public static partial class LayoutOptions;
}
