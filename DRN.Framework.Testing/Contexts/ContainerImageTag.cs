using System.Buffers;
using System.Text.RegularExpressions;

namespace DRN.Framework.Testing.Contexts;

internal static partial class ContainerImageTag
{
    private static readonly SearchValues<char> LowercaseHexChars = SearchValues.Create("0123456789abcdef");
    internal static string Resolve((string? Image, string? Version, string? Digest) configured,
        (string Image, string Version, string Digest) defaults, (string Image, string Version, string Digest) initial)
    {
        var defaultImage = defaults.Image?.Trim();
        var defaultVersion = defaults.Version?.Trim();
        var defaultDigest = defaults.Digest?.Trim();
        var image = string.IsNullOrWhiteSpace(configured.Image) ? defaultImage : configured.Image.Trim();
        var version = string.IsNullOrWhiteSpace(configured.Version) ? defaultVersion : configured.Version.Trim();
        ArgumentException.ThrowIfNullOrWhiteSpace(image);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        var digest = configured.Digest?.Trim();
        // A replacement image or version needs its own digest.
        var matchesInitial = defaultImage == initial.Image && defaultVersion == initial.Version && defaultDigest == initial.Digest;
        if (string.IsNullOrWhiteSpace(digest) && image == defaultImage && version == defaultVersion &&
            (matchesInitial || defaultDigest != initial.Digest))
            digest = defaultDigest;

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
        if (hexLength > 0 && (checksum.Length != hexLength || checksum.ContainsAnyExcept(LowercaseHexChars)))
            throw new ArgumentException($"Expected {hexLength} lowercase hexadecimal characters in the image checksum.", nameof(configured));
        return $"{tag}@{digest}";
    }

    [GeneratedRegex(@"\A(?<algorithm>[a-z0-9]+(?:[+._-][a-z0-9]+)*):(?<checksum>[a-zA-Z0-9=_-]+)\z",
        RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DigestPattern();
}
