using System.Buffers;
using System.Text.Json;
using DRN.Framework.SharedKernel.Attributes;

namespace DRN.Framework.Hosting.DrnProgram;

/// <summary>Safe version requests and npm override targets for a package name across the host's dependency tree.</summary>
[IgnoreLog]
public sealed record ApplicationDependencyOverride(string? Requested, string? Target, bool IsConditional);

/// <summary>One library, framework declaration or locked frontend package.</summary>
[IgnoreLog]
public readonly record struct ApplicationDependency(string Name, string Version, string Kind)
{
    public ApplicationDependencyOverride? Override { get; init; }

    internal static int Compare(ApplicationDependency left, ApplicationDependency right)
    {
        var byName = string.CompareOrdinal(left.Name, right.Name);
        return byName != 0 ? byName : string.CompareOrdinal(left.Version, right.Version);
    }
}

/// <summary>One dependency type, with identities in ordinal name and version order.</summary>
[IgnoreLog]
public sealed record ApplicationDependencyGroup(string Kind, IReadOnlyList<ApplicationDependency> Libraries)
{
    internal static IReadOnlyList<ApplicationDependencyGroup> GroupLibraries(IReadOnlyList<ApplicationDependency> libraries)
    {
        if (libraries.Count == 0) return [];
        var groups = new Dictionary<string, List<ApplicationDependency>>(StringComparer.Ordinal);
        for (var i = 0; i < libraries.Count; i++)
        {
            var item = libraries[i];
            if (!groups.TryGetValue(item.Kind, out var group))
            {
                group = [];
                groups.Add(item.Kind, group);
            }
            group.Add(item);
        }

        var result = new List<ApplicationDependencyGroup>(groups.Count);
        foreach (var group in groups)
            result.Add(new ApplicationDependencyGroup(group.Key, group.Value.AsReadOnly()));
        result.Sort(static (left, right) => string.CompareOrdinal(left.Kind, right.Kind));
        return result.AsReadOnly();
    }
}

/// <summary>Host dependencies. IsAvailable and Libraries describe .deps.json independently of framework and npm sources.</summary>
[IgnoreLog]
public sealed record ApplicationDependencySummary(bool IsAvailable, IReadOnlyList<ApplicationDependency> Libraries)
{
    internal const int MaxManifestBytes = 4 * 1024 * 1024;
    private static readonly SearchValues<char> InvalidPartCharacters = SearchValues.Create("/\\:\0\r\n");
    private static readonly ApplicationDependencySummary Unavailable = new(false, []);

    public IReadOnlyList<ApplicationDependencyGroup> LibraryGroups { get; } = ApplicationDependencyGroup.GroupLibraries(Libraries);

    /// <summary>Shared framework versions declared by the host, or null when unavailable.</summary>
    public ApplicationDependencyGroup? Frameworks { get; init; }

    /// <summary>Locked npm identities grouped by scope and directness, or null when unavailable.</summary>
    public IReadOnlyList<ApplicationDependencyGroup>? Frontend { get; init; }

    internal static ApplicationDependencySummary Read(string applicationName, string directory, string? contentRoot = null)
    {
        if (!IsValidPart(applicationName)) return Unavailable;

        var libraries = ReadManifest(directory, applicationName + ".deps.json", ReadLibraries);
        var frameworks = ReadManifest(directory, applicationName + ".runtimeconfig.json", ReadFrameworks);
        var frontend = FrontendDependencies.Read(applicationName, contentRoot ?? directory);
        if (libraries == null && frameworks == null && frontend == null) return Unavailable;

        return new ApplicationDependencySummary(libraries != null, libraries ?? [])
        {
            Frameworks = frameworks,
            Frontend = frontend
        };
    }

    internal static JsonDocument? OpenManifest(string directory, string fileName)
    {
        var path = Path.Combine(directory, fileName);
        if (!File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        if (stream.Length is 0 or > MaxManifestBytes) return null;
        return JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
    }

    internal static bool IsManifestError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException;

    private static T? ReadManifest<T>(string directory, string fileName, Func<JsonElement, T?> project) where T : class
    {
        try
        {
            using var document = OpenManifest(directory, fileName);
            return document == null ? null : project(document.RootElement);
        }
        catch (Exception exception) when (IsManifestError(exception))
        {
            return null;
        }
    }

    private static IReadOnlyList<ApplicationDependency>? ReadLibraries(JsonElement root)
    {
        if (!root.TryGetProperty("libraries", out var libraries) || libraries.GetPropertyCount() == 0) return null;

        var entries = new List<ApplicationDependency>(libraries.GetPropertyCount());
        foreach (var library in libraries.EnumerateObject())
        {
            var key = library.Name;
            var separator = key.IndexOf('/');
            if (separator < 1 || !library.Value.TryGetProperty("type", out var type)) return null;
            var kind = GetLibraryKind(type);
            var name = key[..separator];
            var version = key[(separator + 1)..];
            if (kind == null || !IsValidPart(name) || !IsValidPart(version) || !IsValidPart(kind)) return null;
            entries.Add(new ApplicationDependency(name, version, kind));
        }

        entries.Sort(ApplicationDependency.Compare);
        return entries.AsReadOnly();
    }

    private static ApplicationDependencyGroup? ReadFrameworks(JsonElement root)
    {
        if (!root.TryGetProperty("runtimeOptions", out var options)) return null;
        List<ApplicationDependency> frameworks = [];
        if (options.TryGetProperty("framework", out var single) && !AddFramework(single, frameworks)) return null;
        if (!AddFrameworks(options, "frameworks", frameworks) ||
            !AddFrameworks(options, "includedFrameworks", frameworks)) return null;

        if (frameworks.Count == 0) return null;
        frameworks.Sort(ApplicationDependency.Compare);
        return new ApplicationDependencyGroup("framework", frameworks.AsReadOnly());
    }

    private static bool AddFrameworks(JsonElement options, string property, List<ApplicationDependency> frameworks)
    {
        if (!options.TryGetProperty(property, out var items)) return true;
        foreach (var item in items.EnumerateArray())
            if (!AddFramework(item, frameworks)) return false;
        return true;
    }

    private static bool AddFramework(JsonElement item, List<ApplicationDependency> frameworks)
    {
        if (!item.TryGetProperty("name", out var name) || name.GetString() is not { } id || !IsValidPart(id) ||
            !item.TryGetProperty("version", out var version) || version.GetString() is not { } value || !IsValidPart(value))
            return false;
        frameworks.Add(new ApplicationDependency(id, value, "framework"));
        return true;
    }

    private static string? GetLibraryKind(JsonElement type)
    {
        if (type.ValueEquals("package"u8)) return "package";
        if (type.ValueEquals("project"u8)) return "project";
        return type.GetString();
    }

    private static bool IsValidPart(string value) =>
        !string.IsNullOrWhiteSpace(value) && !value.AsSpan().ContainsAny(InvalidPartCharacters);
}
