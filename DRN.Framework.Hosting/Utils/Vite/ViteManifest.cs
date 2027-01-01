using System.Collections.Frozen;
using System.IO.Enumeration;
using System.Text.Json;
using DRN.Framework.Hosting.Utils.Vite.Models;
using DRN.Framework.SharedKernel;
using DRN.Framework.SharedKernel.Extensions;
using DRN.Framework.Utils.Extensions;
using Microsoft.AspNetCore.Hosting;

namespace DRN.Framework.Hosting.Utils.Vite;

public interface IViteManifest
{
    string ManifestRootPath { get; }
    ViteManifestItem? GetManifestItem(string entryName);
    IReadOnlyCollection<ViteManifestItem> GetAllManifestItems();
}

[Singleton<IViteManifest>]
public class ViteManifest(IWebHostEnvironment environment) : IViteManifest
{
    private const string ManifestRootDefault = "wwwroot";
    private const string ViteManifestDirectoryName = ".vite";
    private const string ViteBuildOutputPrefix = "buildwww/";
    private const string NodeModulesPrefix = "node_modules/";

    private static readonly JsonSerializerOptions ManifestOptions = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        MaxDepth = 32
    };

    private volatile FrozenDictionary<string, ViteManifestItem>? _manifestCache;
    private readonly Lock _lock = new();

    public string ManifestRootPath => ResolveManifestRootPath();

    public ViteManifestItem? GetManifestItem(string entryName) =>
        GetManifest().TryGetValue(GetSourceEntryName(entryName) ?? entryName, out var item) ? item : null;

    /// <summary>
    /// Returns all parsed Vite manifest items across all discovered .vite/manifest.json files.
    /// Triggers lazy initialization if the manifest has not been loaded yet.
    /// </summary>
    public IReadOnlyCollection<ViteManifestItem> GetAllManifestItems() => GetManifest().Values;

    public static bool IsViteOrigin(string path) => SourceEntryStart(path) >= 0;

    internal static string? GetSourceEntryName(string path)
    {
        var start = SourceEntryStart(path);
        return start < 0 ? null : path[start..];
    }

    private static int SourceEntryStart(string path)
    {
        var start = 0;
        if (path.StartsWith("~/", StringComparison.Ordinal))
            start = 2;
        else if (path.StartsWith('/'))
            start = 1;

        var candidate = path.AsSpan(start);
        var isSource = candidate.StartsWith(ViteBuildOutputPrefix, StringComparison.OrdinalIgnoreCase) ||
                       candidate.StartsWith(NodeModulesPrefix, StringComparison.OrdinalIgnoreCase);
        return isSource ? start : -1;
    }

    private FrozenDictionary<string, ViteManifestItem> GetManifest()
    {
        if (_manifestCache is { } cache)
            return cache;
        lock (_lock)
            return _manifestCache ??= LoadManifest();
    }

    private FrozenDictionary<string, ViteManifestItem> LoadManifest()
    {
        var manifestRoot = ManifestRootPath;
        if (!Directory.Exists(manifestRoot))
            return FrozenDictionary<string, ViteManifestItem>.Empty;

        var cache = new Dictionary<string, ViteManifestItem>(StringComparer.Ordinal);
        var outputs = new Dictionary<string, ViteManifestItem>(StringComparer.Ordinal);

        foreach (var manifestFile in GetManifestFiles(manifestRoot))
            try
            {
                AddManifestFile(cache, outputs, manifestRoot, manifestFile);
            }
            catch (Exception e) when (e is not ConfigurationException)
            {
                throw ExceptionFor.Configuration($"Failed to parse Vite manifest at {manifestFile}", e);
            }

        // The static file provider always reserves each logical output's .br URL.
        var conflict = outputs.Values.FirstOrDefault(item => outputs.ContainsKey(item.SidecarPath));
        if (conflict != null)
            throw ExceptionFor.Configuration($"Vite output '{conflict.SidecarPath}' also names the Brotli sidecar of '{conflict.Path}'.");

        return cache.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private string ResolveManifestRootPath()
    {
        var manifestRoot = string.IsNullOrWhiteSpace(environment.WebRootPath)
            ? Path.Combine(environment.ContentRootPath, ManifestRootDefault)
            : environment.WebRootPath;

        return manifestRoot.NormalizeDirectoryPath();
    }

    private static FileSystemEnumerable<string> GetManifestFiles(string manifestRoot)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.None,
            IgnoreInaccessible = true
        };

        // Keep hidden .vite directories visible without following linked directory trees.
        return new FileSystemEnumerable<string>(manifestRoot, static (ref FileSystemEntry entry) =>
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                throw ExceptionFor.Configuration($"Vite manifest directory cannot be a symbolic link or reparse point: {entry.ToFullPath()}");
            return Path.Combine(entry.ToFullPath(), "manifest.json");
        }, options)
        {
            ShouldRecursePredicate = static (ref FileSystemEntry entry) => (entry.Attributes & FileAttributes.ReparsePoint) == 0,
            ShouldIncludePredicate = static (ref FileSystemEntry entry) =>
                entry.FileName.Equals(ViteManifestDirectoryName, PathExtensions.PathComparison) &&
                (entry.IsDirectory || (entry.Attributes & FileAttributes.ReparsePoint) != 0)
        };
    }

    private static void AddManifestFile(Dictionary<string, ViteManifestItem> cache, Dictionary<string, ViteManifestItem> outputs,
        string manifestRoot, string manifestFile)
    {
        var canonicalManifestFile = manifestRoot.GetPathWithinDirectory(manifestFile);
        if (!File.Exists(canonicalManifestFile))
            return;

        using var stream = File.OpenRead(canonicalManifestFile);
        var manifest = JsonSerializer.Deserialize<Dictionary<string, ManifestEntry>>(stream, ManifestOptions)
                       ?? throw ExceptionFor.Configuration($"Expected a JSON object in Vite manifest at {manifestFile}");

        var manifestDir = Path.GetDirectoryName(canonicalManifestFile)!;
        var scriptDir = Path.GetDirectoryName(manifestDir)!;
        var relativeDir = Path.GetRelativePath(manifestRoot, scriptDir).Replace(Path.DirectorySeparatorChar, '/');
        if (relativeDir != "." && !IsRelativeAssetPath(relativeDir))
            throw ExceptionFor.Configuration($"Invalid Vite output directory for manifest at {manifestFile}");
        var outputDir = relativeDir == "." ? "/" : $"/{relativeDir}/";

        foreach (var (key, value) in manifest)
        {
            var item = ResolveManifestItem(key, value, manifestFile, scriptDir, outputDir);
            var entryName = GetSourceEntryName(key) ?? key;
            if (!cache.TryAdd(entryName, item))
                throw ExceptionFor.Configuration($"Duplicate Vite entry '{key}' in manifest at {manifestFile}. Already mapped to '{cache[entryName].Path}'.");
            if (!outputs.TryAdd(item.Path, item))
            {
                var existing = outputs[item.Path];
                if (item.Hash != existing.Hash || item.BrotliOnly != existing.BrotliOnly)
                    throw ExceptionFor.Configuration($"Conflicting Vite entries for '{item.Path}' in manifest at {manifestFile}");
            }
        }
    }

    private static ViteManifestItem ResolveManifestItem(string key, ManifestEntry value, string manifestFile, string scriptDir, string outputDir)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw ExceptionFor.Configuration($"Empty entry name in Vite manifest at {manifestFile}");
        if (!IsRelativeAssetPath(value.File))
            throw ExceptionFor.Configuration($"Vite manifest at {manifestFile} references an invalid file or a file outside its output directory: {value.File}");

        var originalPath = ResolveAssetPath(value.File);
        var sidecarFile = value.File + ".br";
        var sidecarPath = ResolveAssetPath(sidecarFile);
        var deployedFile = value.BrotliOnly ? sidecarFile : value.File;
        var deployedPath = value.BrotliOnly ? sidecarPath : originalPath;

        if (!File.Exists(deployedPath))
            throw ExceptionFor.Configuration($"Vite manifest at {manifestFile} references missing file: {deployedFile} (resolved path: {deployedPath})");

        Span<byte> digest = stackalloc byte[32];
        if (value.Hash is not { Length: 44 } || !Convert.TryFromBase64String(value.Hash, digest, out var written) || written != digest.Length)
            throw ExceptionFor.Configuration($"Vite manifest at {manifestFile} requires a base64 SHA-256 hash for {value.File}. Configure the frontend build to hash the uncompressed bytes and regenerate the manifest.");

        return new ViteManifestItem(value.File, value.Src ?? key, outputDir, value.Hash, value.BrotliOnly,
            value.BrotliOnly || File.Exists(sidecarPath));

        string ResolveAssetPath(string file)
        {
            try
            {
                return scriptDir.GetPathWithinDirectory(file);
            }
            catch (ArgumentException e)
            {
                throw ExceptionFor.Configuration($"Vite manifest at {manifestFile} references file outside its output directory: {file}", e);
            }
        }
    }

    private static bool IsRelativeAssetPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.EndsWith(' '))
            return false;

        if (path.Any(static c => char.IsControl(c) || c is '\\' or '?' or '#' or '%'))
            return false;

        foreach (var range in path.AsSpan().Split('/'))
            if (path.AsSpan()[range] is "" or "." or "..")
                return false;

        return true;
    }

    private readonly record struct ManifestEntry(string File, string? Src, string Hash, bool BrotliOnly);
}
