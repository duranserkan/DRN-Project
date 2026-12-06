using System.Text.RegularExpressions;

namespace DRN.Framework.Testing.Contexts;

internal static partial class ContainerImageTag
{
    internal static string Resolve((string? Image, string? Version, string? Digest) configured,
        (string Image, string Version, string Digest) defaults, (string Image, string Version, string Digest) initial)
    {
        var image = string.IsNullOrWhiteSpace(configured.Image) ? defaults.Image : configured.Image.Trim();
        var version = string.IsNullOrWhiteSpace(configured.Version) ? defaults.Version : configured.Version.Trim();
        ArgumentException.ThrowIfNullOrWhiteSpace(image);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        var digest = configured.Digest?.Trim();
        // A replacement image or version needs its own digest.
        if (string.IsNullOrWhiteSpace(digest) && image == defaults.Image && version == defaults.Version &&
            (defaults == initial || defaults.Digest != initial.Digest))
            digest = defaults.Digest?.Trim();

        var tag = $"{image}:{version}";
        if (string.IsNullOrWhiteSpace(digest)) return tag;
        var match = DigestPattern().Match(digest);
        if (!match.Success)
            throw new ArgumentException("Expected an image digest in algorithm:checksum format.", nameof(configured));

        var hexLength = match.Groups["algorithm"].ValueSpan switch
        {
            "sha256" => 64,
            "sha512" => 128,
            _ => 0
        };
        var checksum = match.Groups["checksum"].ValueSpan;
        if (hexLength > 0 && (checksum.Length != hexLength || checksum.ContainsAnyExcept("0123456789abcdef")))
            throw new ArgumentException($"Expected {hexLength} lowercase hexadecimal characters in the image checksum.", nameof(configured));
        return $"{tag}@{digest}";
    }

    [GeneratedRegex(@"\A(?<algorithm>[a-z0-9]+(?:[+._-][a-z0-9]+)*):(?<checksum>[a-zA-Z0-9=_-]+)\z",
        RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DigestPattern();
}
