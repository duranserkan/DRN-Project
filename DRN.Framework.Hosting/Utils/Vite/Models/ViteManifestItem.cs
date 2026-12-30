using System.Text.Json.Serialization;

namespace DRN.Framework.Hosting.Utils.Vite.Models;

public class ViteManifestItem
{
    private const string HashNotFoundPlaceholder = "HashNotFound";

    [JsonConstructor]
    private ViteManifestItem(string file, string src, string outputDir = "/", string hash = "", bool brotliOnly = false)
        : this(file, src, outputDir, hash, brotliOnly, brotliOnly)
    {
    }

    internal ViteManifestItem(string file, string src, string outputDir, string hash, bool brotliOnly, bool hasBrotli)
    {
        Path = $"{outputDir}{file}";
        SidecarPath = Path + ".br";
        BrowserPath = hasBrotli ? SidecarPath : Path;
        File = file;
        BrotliOnly = brotliOnly;
        Src = src;
        OutputDir = outputDir;
        Hash = hash;
        Integrity = $"sha256-{hash}";

        var stem = System.IO.Path.GetFileNameWithoutExtension(file.AsSpan());
        var separator = stem.LastIndexOf('.');
        ShortHash = separator < 0 ? HashNotFoundPlaceholder : stem[(separator + 1)..].ToString();
    }

    internal string SidecarPath { get; }
    public string BrowserPath { get; }
    public string Path { get; }
    public string File { get; }
    public bool BrotliOnly { get; }
    public string Src { get; }
    public string OutputDir { get; }
    public string Hash { get; }
    public string ShortHash { get; }
    public string Integrity { get; }
}
