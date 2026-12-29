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
            if (!ReadDeclarations(manifest.RootElement, project, "optionalDependencies", Direct, direct) ||
                !ReadDeclarations(manifest.RootElement, project, "dependencies", Direct, direct) ||
                !ReadDeclarations(manifest.RootElement, project, "devDependencies", Development, direct))
                return null;

            var overrides = manifest.RootElement.TryGetProperty("overrides", out var rules)
                ? ReadGlobalPins(rules, direct)
                : null;
            return ReadPackages(packages, direct, overrides);
        }
        catch (Exception exception) when (ApplicationDependencySummary.IsManifestError(exception))
        {
            return null;
        }
    }

    private static bool ReadDeclarations(JsonElement manifest, JsonElement project, string property, string kind,
        Dictionary<string, ApplicationDependency> direct)
    {
        var hasLocked = project.TryGetProperty(property, out var locked);
        if (!manifest.TryGetProperty(property, out var dependencies)) return !hasLocked;
        var hasOverrides = property == "dependencies" && direct.Count > 0;
        if (!hasOverrides && (!hasLocked || !JsonElement.DeepEquals(dependencies, locked))) return false;

        var matched = 0;
        foreach (var item in dependencies.EnumerateObject())
        {
            var name = item.Name;
            if (hasOverrides)
            {
                // npm can omit the regular declaration when an optional dependency overrides it.
                var overridden = direct.ContainsKey(name);
                if (hasLocked && locked.TryGetProperty(name, out var pin))
                {
                    matched++;
                    if (!overridden && !JsonElement.DeepEquals(item.Value, pin)) return false;
                }
                else if (!overridden) return false;
                if (overridden) continue;
            }
            if (item.Value.GetString() is not { } version ||
                !direct.TryAdd(name, new ApplicationDependency(name, version, kind))) return false;
        }
        return !hasOverrides || !hasLocked || matched == locked.GetPropertyCount();
    }

    private static Dictionary<string, string>? ReadGlobalPins(JsonElement rules, Dictionary<string, ApplicationDependency> direct)
    {
        Dictionary<string, string>? pins = null;
        foreach (var rule in rules.EnumerateObject())
        {
            var name = rule.Name;
            var value = rule.Value;
            if (!IsPackageName(name)) continue;
            if (value.ValueKind == JsonValueKind.Object)
            {
                if (!value.TryGetProperty(".", out var self)) continue;
                value = self;
            }
            if (value.GetString() is not { } spec) continue;
            if (spec.StartsWith('$') && direct.TryGetValue(spec[1..], out var reference))
                spec = reference.Version;
            if (!IsVersion(spec)) continue;
            var suffix = spec.AsSpan().IndexOfAny('-', '+');
            var core = suffix < 0 ? spec.AsSpan() : spec.AsSpan(0, suffix);
            if (core.Count('.') != 2 || core.ContainsAnyExcept("0123456789.")) continue;
            pins ??= [with(StringComparer.Ordinal)];
            pins.Add(name, spec);
        }
        if (pins != null) ExcludeContextualPins(rules, pins, false);
        return pins;
    }

    // Hoisting hides ancestry. Only npm can decide which contextual rule won for a given installation.
    private static void ExcludeContextualPins(JsonElement rules, Dictionary<string, string> pins, bool nested)
    {
        foreach (var rule in rules.EnumerateObject())
        {
            if (rule.NameEquals(".")) continue;
            var name = rule.Name;
            var qualifier = name.LastIndexOf('@');
            if (qualifier > 0) pins.Remove(name[..qualifier]);
            else if (nested) pins.Remove(name);
            if (rule.Value.ValueKind == JsonValueKind.Object)
                ExcludeContextualPins(rule.Value, pins, true);
        }
    }

    private static IReadOnlyList<ApplicationDependencyGroup>? ReadPackages(JsonElement packages,
        Dictionary<string, ApplicationDependency> direct, Dictionary<string, string>? overrides)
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
            if (overrides != null && overrides.TryGetValue(name, out var pin) && !resolved.ValueEquals(pin))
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
