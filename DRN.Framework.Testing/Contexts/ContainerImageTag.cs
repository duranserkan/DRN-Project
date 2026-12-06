namespace DRN.Framework.Testing.Contexts;

internal static class ContainerImageTag
{
    internal static string Resolve((string? Image, string? Version, string? Digest) configured,
        (string Image, string Version, string Digest) defaults, (string Image, string Version, string Digest) initial)
    {
        var image = configured.Image ?? defaults.Image;
        var version = configured.Version ?? defaults.Version;
        var digest = configured.Digest;
        // A replacement image or version needs its own digest.
        if (string.IsNullOrWhiteSpace(digest) && image == defaults.Image && version == defaults.Version &&
            (defaults == initial || defaults.Digest != initial.Digest))
            digest = defaults.Digest;

        var tag = $"{image}:{version}";
        return string.IsNullOrWhiteSpace(digest) ? tag : $"{tag}@{digest}";
    }
}
