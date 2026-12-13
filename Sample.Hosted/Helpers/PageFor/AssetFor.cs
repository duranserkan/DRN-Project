namespace Sample.Hosted.Helpers.PageFor;

public partial class SamplePageFor
{
    public AssetFor Asset { get; } = new();
}

// Only PageForBase groups contribute paths to MFA redirects.
public sealed class AssetFor
{
    public string FaviconUrl { get; } = "/images/100.jpeg";
}
