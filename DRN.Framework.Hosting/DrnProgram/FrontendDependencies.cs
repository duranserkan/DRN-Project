using System.Buffers;
using System.Collections.ObjectModel;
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
    private static readonly SearchValues<char> RangeCharacters = SearchValues.Create("0123456789.xX*^~<>= |-");
    private static readonly SearchValues<char> VersionCoreCharacters = SearchValues.Create("0123456789.");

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
                ? ReadOverrides(rules, packages, direct)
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
        if (property == "dependencies" && direct.Count > 0)
            return ReadDependenciesWithOptionalOverrides(dependencies, locked, direct);
        if (!hasLocked || !JsonElement.DeepEquals(dependencies, locked)) return false;

        foreach (var item in dependencies.EnumerateObject())
            if (!AddDeclaration(item.Name, item.Value, kind, direct)) return false;
        return true;
    }

    private static bool ReadDependenciesWithOptionalOverrides(JsonElement dependencies, JsonElement locked,
        Dictionary<string, ApplicationDependency> direct)
    {
        var hasLocked = locked.ValueKind != JsonValueKind.Undefined;
        var matched = 0;
        foreach (var item in dependencies.EnumerateObject())
        {
            var name = item.Name;
            // npm can omit the regular declaration when an optional dependency overrides it.
            var overridden = direct.ContainsKey(name);
            if (hasLocked && locked.TryGetProperty(name, out var pin))
            {
                matched++;
                if (!overridden && !JsonElement.DeepEquals(item.Value, pin)) return false;
            }
            else if (!overridden) return false;
            if (!overridden && !AddDeclaration(name, item.Value, Direct, direct)) return false;
        }
        return !hasLocked || matched == locked.GetPropertyCount();
    }

    private static bool AddDeclaration(string name, JsonElement value, string kind, Dictionary<string, ApplicationDependency> direct) =>
        value.GetString() is { } version && direct.TryAdd(name, new ApplicationDependency(name, version, kind));

    private sealed class OverrideRequests
    {
        internal readonly SortedSet<string> Requested = [with(StringComparer.Ordinal)];
        internal readonly SortedSet<string> Targets = [with(StringComparer.Ordinal)];
        internal bool Conditional;
    }

    private static Dictionary<string, ApplicationDependencyOverride>? ReadOverrides(JsonElement rules, JsonElement packages,
        Dictionary<string, ApplicationDependency> direct)
    {
        var requests = new Dictionary<string, OverrideRequests>(StringComparer.Ordinal);
        CollectRules(rules, direct.GetAlternateLookup<ReadOnlySpan<char>>(), requests, false);
        if (requests.Count == 0) return null;

        // Hoisting hides ancestry. Keep requests by package name rather than guessing which parent owns a location.
        foreach (var entry in packages.EnumerateObject())
        {
            if (entry.NameEquals("")) continue;
            CollectRequests(entry.Value, "dependencies", requests);
            CollectRequests(entry.Value, "optionalDependencies", requests);
            CollectRequests(entry.Value, "peerDependencies", requests);
        }

        var result = new Dictionary<string, ApplicationDependencyOverride>(requests.Count, StringComparer.Ordinal);
        foreach (var (name, request) in requests)
        {
            if (direct.TryGetValue(name, out var declaration) && IsVersion(declaration.Version))
                request.Requested.Add(declaration.Version);
            result.Add(name, new ApplicationDependencyOverride(
                request.Requested.Count == 0 ? null : string.Join(", ", request.Requested),
                request.Targets.Count == 0 ? null : string.Join(", ", request.Targets), request.Conditional));
        }
        return result;
    }

    private static void CollectRules(JsonElement rules, Dictionary<string, ApplicationDependency>.AlternateLookup<ReadOnlySpan<char>> direct,
        Dictionary<string, OverrideRequests> requests, bool nested)
    {
        foreach (var rule in rules.EnumerateObject())
        {
            if (rule.NameEquals(".")) continue;
            var name = rule.Name;
            var qualifier = name.LastIndexOf('@');
            if (qualifier > 0) name = name[..qualifier];
            var value = rule.Value;
            if (!IsPackageName(name)) continue;
            if (value.ValueKind == JsonValueKind.Object)
            {
                CollectRules(value, direct, requests, true);
                if (!value.TryGetProperty(".", out var self)) continue;
                value = self;
            }
            AddOverrideTarget(name, value, nested || qualifier > 0, direct, requests);
        }
    }

    private static void AddOverrideTarget(string name, JsonElement value, bool conditional,
        Dictionary<string, ApplicationDependency>.AlternateLookup<ReadOnlySpan<char>> direct, Dictionary<string, OverrideRequests> requests)
    {
        if (!requests.TryGetValue(name, out var request))
        {
            request = new OverrideRequests();
            requests.Add(name, request);
        }
        request.Conditional |= conditional;
        if (value.GetString() is not { } spec) return;
        if (spec.StartsWith('$') && direct.TryGetValue(spec.AsSpan(1), out var reference))
            spec = reference.Version;
        if (IsSafeRequest(spec)) request.Targets.Add(spec);
    }

    private static void CollectRequests(JsonElement package, string property, Dictionary<string, OverrideRequests> requests)
    {
        if (!package.TryGetProperty(property, out var dependencies)) return;
        foreach (var dependency in dependencies.EnumerateObject())
            if (requests.TryGetValue(dependency.Name, out var request) &&
                dependency.Value.GetString() is { } spec && IsSafeRequest(spec))
                request.Requested.Add(spec);
    }

    private static bool IsSafeRequest(string spec) => IsVersion(spec) ||
        spec.Length is > 0 and <= 256 && !spec.AsSpan().ContainsAnyExcept(RangeCharacters);

    private static bool IsExactPin(string spec)
    {
        if (!IsVersion(spec)) return false;
        var suffix = spec.AsSpan().IndexOfAny('-', '+');
        var core = suffix < 0 ? spec.AsSpan() : spec.AsSpan(0, suffix);
        return core.Count('.') == 2 && !core.ContainsAnyExcept(VersionCoreCharacters);
    }

    private static ReadOnlyCollection<ApplicationDependencyGroup>? ReadPackages(JsonElement packages,
        Dictionary<string, ApplicationDependency> direct, Dictionary<string, ApplicationDependencyOverride>? overrides)
    {
        List<ApplicationDependency> application = [];
        List<ApplicationDependency> development = [];
        List<ApplicationDependency> transitive = [];
        List<ApplicationDependency> tools = [];
        var directByName = direct.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var entry in packages.EnumerateObject())
        {
            if (entry.NameEquals("")) continue;
            if (ReadPackage(entry, directByName, overrides) is not { } package) return null;
            var group = package.Kind switch
            {
                Direct => application,
                Development => development,
                Transitive => transitive,
                TransitiveDevelopment => tools,
                _ => null
            };
            if (group == null) return null;
            group.Add(package);
        }
        if (direct.Count != 0) return null;

        List<ApplicationDependencyGroup> groups = [with(4)];
        AddGroup(groups, application);
        AddGroup(groups, development);
        AddGroup(groups, transitive);
        AddGroup(groups, tools);
        return groups.AsReadOnly();
    }

    private static ApplicationDependency? ReadPackage(JsonProperty entry,
        Dictionary<string, ApplicationDependency>.AlternateLookup<ReadOnlySpan<char>> direct,
        Dictionary<string, ApplicationDependencyOverride>? overrides)
    {
        var path = entry.Name;
        if (!path.StartsWith(Modules, StringComparison.Ordinal)) return null;
        var modulesStart = path.LastIndexOf("/node_modules/", StringComparison.Ordinal) + 1;
        var nameSpan = path.AsSpan(modulesStart + Modules.Length);
        if (!IsPackageName(nameSpan) || !entry.Value.TryGetProperty("version", out var resolved)) return null;
        ApplicationDependency declaration = default;
        var isDirect = modulesStart == 0 && direct.Remove(nameSpan, out _, out declaration);
        var name = isDirect ? declaration.Name : nameSpan.ToString();
        var rule = overrides?.GetValueOrDefault(name);
        if (rule is { IsConditional: false, Target: { } pin } && IsExactPin(pin) && !resolved.ValueEquals(pin))
            return null;

        if (isDirect)
        {
            if (!IsVersion(declaration.Version) || !resolved.ValueEquals(declaration.Version)) return null;
            return declaration with { Override = rule };
        }

        if (resolved.GetString() is not { } version || !IsVersion(version)) return null;
        var dev = entry.Value.TryGetProperty("dev", out var flag) && flag.GetBoolean();
        return new ApplicationDependency(name, version, dev ? TransitiveDevelopment : Transitive) { Override = rule };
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
