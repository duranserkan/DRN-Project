using System.Buffers;
using System.Text.Json;

namespace DRN.Framework.Hosting.DrnProgram;

internal static class FrontendDependencies
{
    private const string Modules = "node_modules/";
    private const string Direct = "npm";
    private const string Development = "npm-dev";
    private const string Transitive = "npm-transitive";
    private const string TransitiveDevelopment = "npm-dev-transitive";
    private const string LettersAndDigits = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    private static readonly SearchValues<char> NameCharacters = SearchValues.Create(LettersAndDigits + "-._~");
    private static readonly SearchValues<char> VersionCharacters = SearchValues.Create(LettersAndDigits + ".-+");

    internal static IReadOnlyList<ApplicationDependencyGroup>? Read(string applicationName, string contentRoot)
    {
        try
        {
            using var manifest = ApplicationDependencySummary.OpenManifest(contentRoot, "package.json");
            if (manifest == null || !manifest.RootElement.TryGetProperty("name", out var name) ||
                name.GetString() is not { } packageName || !packageName.Equals(applicationName, StringComparison.OrdinalIgnoreCase))
                return null;

            // Test hosts can share an output directory. Only accept the matching host's consistent lockfile.
            using var file = ApplicationDependencySummary.OpenManifest(contentRoot, "package-lock.json");
            if (file == null) return null;
            var root = file.RootElement;
            if (!root.TryGetProperty("lockfileVersion", out var format) || !format.TryGetInt32(out var version) ||
                version is not (2 or 3) || !root.TryGetProperty("packages", out var packages) ||
                !packages.TryGetProperty("", out var project) || !project.TryGetProperty("name", out var lockedName) ||
                !lockedName.ValueEquals(packageName))
                return null;

            var direct = new Dictionary<string, ApplicationDependency>(StringComparer.Ordinal);
            if (!ReadDeclarations(manifest.RootElement, project, "dependencies", Direct, direct) ||
                !ReadDeclarations(manifest.RootElement, project, "devDependencies", Development, direct))
                return null;

            return ReadPackages(packages, direct);
        }
        catch (Exception exception) when (ApplicationDependencySummary.IsManifestError(exception))
        {
            return null;
        }
    }

    private static bool ReadDeclarations(JsonElement manifest, JsonElement project, string property, string kind,
        Dictionary<string, ApplicationDependency> direct)
    {
        var declared = manifest.TryGetProperty(property, out var dependencies);
        if (project.TryGetProperty(property, out var locked) != declared) return false;
        if (!declared) return true;
        if (!JsonElement.DeepEquals(dependencies, locked)) return false;

        foreach (var item in dependencies.EnumerateObject())
        {
            var name = item.Name;
            if (item.Value.GetString() is not { } version ||
                !direct.TryAdd(name, new ApplicationDependency(name, version, kind))) return false;
        }
        return true;
    }

    private static IReadOnlyList<ApplicationDependencyGroup>? ReadPackages(JsonElement packages,
        Dictionary<string, ApplicationDependency> direct)
    {
        List<ApplicationDependency> application = [];
        List<ApplicationDependency> development = [];
        List<ApplicationDependency> transitive = [];
        List<ApplicationDependency> tools = [];
        foreach (var entry in packages.EnumerateObject())
        {
            if (entry.NameEquals("")) continue;
            var path = entry.Name;
            if (!path.StartsWith(Modules, StringComparison.Ordinal)) return null;
            var modulesStart = path.LastIndexOf("/node_modules/", StringComparison.Ordinal) + 1;
            var name = path[(modulesStart + Modules.Length)..];
            if (!IsPackageName(name) || !entry.Value.TryGetProperty("version", out var resolved))
                return null;

            if (modulesStart == 0 && direct.Remove(name, out var declaration))
            {
                if (!IsVersion(declaration.Version) || !resolved.ValueEquals(declaration.Version)) return null;
                (declaration.Kind == Direct ? application : development).Add(declaration);
                continue;
            }

            if (resolved.GetString() is not { } version || !IsVersion(version)) return null;
            var dev = entry.Value.TryGetProperty("dev", out var flag) && flag.GetBoolean();
            (dev ? tools : transitive).Add(new ApplicationDependency(name, version, dev ? TransitiveDevelopment : Transitive));
        }
        if (direct.Count != 0) return null;

        List<ApplicationDependencyGroup> groups = [with(4)];
        AddGroup(groups, application);
        AddGroup(groups, development);
        AddGroup(groups, transitive);
        AddGroup(groups, tools);
        return groups.AsReadOnly();
    }

    private static bool IsPackageName(ReadOnlySpan<char> name)
    {
        if (name.Length is 0 or > 214) return false;
        if (name[0] != '@') return IsNamePart(name);
        var slash = name.IndexOf('/');
        return slash > 1 && IsNamePart(name[1..slash]) && IsNamePart(name[(slash + 1)..]);
    }

    private static bool IsNamePart(ReadOnlySpan<char> part) =>
        !part.IsEmpty && part[0] is not ('.' or '_') && !part.ContainsAnyExcept(NameCharacters);

    private static bool IsVersion(ReadOnlySpan<char> value) =>
        value.Length is > 0 and <= 256 && char.IsAsciiDigit(value[0]) && !value.ContainsAnyExcept(VersionCharacters);

    private static void AddGroup(List<ApplicationDependencyGroup> groups, List<ApplicationDependency> entries)
    {
        if (entries.Count == 0) return;
        entries.Sort(ApplicationDependency.Compare);
        // Multiple nested install locations can resolve to the same identity.
        var count = 1;
        for (var i = 1; i < entries.Count; i++)
            if (entries[i] != entries[count - 1])
                entries[count++] = entries[i];
        entries.RemoveRange(count, entries.Count - count);
        groups.Add(new ApplicationDependencyGroup(entries[0].Kind, entries.AsReadOnly()));
    }
}
