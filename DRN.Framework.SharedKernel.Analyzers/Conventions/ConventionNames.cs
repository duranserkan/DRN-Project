using Microsoft.CodeAnalysis.CSharp;

namespace DRN.Framework.SharedKernel.Analyzers.Conventions;

// Shared by diagnostics and IDE actions so project identity cannot drift between them.
internal static class ConventionNames
{
    internal const string ProjectLayout = "Project";
    internal const string FoldersLayout = "Folders";
    internal const string Databases = "Databases";
    internal const string Configurations = "Configurations";
    internal const string Repositories = "Repositories";
    internal const string MetadataPrefix = "DRN.Conventions.";
    internal const string ProjectNameMetadataKey = MetadataPrefix + "ProjectName";
    internal const string RootNamespaceMetadataKey = MetadataPrefix + RootNamespaceProperty;
    internal const string DomainLayoutMetadataKey = MetadataPrefix + "DomainLayout";
    internal const string DomainMetadataKey = MetadataPrefix + "Domain";
    internal const string RoleMetadataPrefix = MetadataPrefix + "Role.";
    internal const string ContractRoleMetadataKey = RoleMetadataPrefix + "Contract";
    internal const string OwnershipMetadataPrefix = MetadataPrefix + "Ownership.";
    private const string RootNamespaceProperty = "RootNamespace";
    private const string DomainLayoutProperty = "DrnDomainLayout";
    private const string DomainProperty = "DrnDomain";

    internal const string ProjectNameFormat = "project name of the form Organization.Layer or Organization.Layer.Module";

    internal readonly record struct ProjectIdentity(string Organization, string Role, string Module, string Problem,
        bool IsSupportProject = false)
    {
        internal bool AppliesApplicationConventions => Role.Length > 0 && !IsSupportProject;
        internal string DefaultDomain => Module.Length > 0 ? Module : Organization[(Organization.LastIndexOf('.') + 1)..];
    }

    internal readonly record struct OwnerIdentity(string Domain, string Subdomain, bool HasFolderDomain, bool HasExplicitDomain,
        string Module);

    internal readonly record struct ReferenceAssemblyMetadata(
        string ProjectName,
        string RootNamespace,
        bool HasExplicitProjectName,
        bool HasExplicitRootNamespace,
        bool HasExplicitDomainLayout,
        bool HasExplicitDomain,
        string DomainLayout,
        string Domain,
        string ErrorProperty,
        string ErrorProblem,
        string ErrorRemedy)
    {
        internal bool Valid => ErrorProperty.Length == 0;
    }

    internal static string OwnerNamespacePrefix(string domain, string subdomain, bool hasFolderDomain) =>
        hasFolderDomain ? domain + "." + subdomain : subdomain;

    internal static bool IsMissingAggregateSubdomain(string[] parts, int offset, bool isFoldersLayout, string typeName) =>
        isFoldersLayout
            ? parts.Length == offset + 2 && parts[offset + 1] == EntityStem(typeName)
            : parts.Length == offset + 1 && parts[offset] == EntityStem(typeName);

    internal static (string Domain, string Subdomain, bool HasFolderDomain)? InferNamespaceOwner(
        string[] parts, int offset, bool isFoldersLayout, string defaultDomain)
    {
        if (isFoldersLayout)
            return offset + 1 < parts.Length ? (parts[offset], parts[offset + 1], true) : null;
        return offset < parts.Length ? (defaultDomain, parts[offset], false) : null;
    }

    internal static bool TryReadAssemblyMetadata(AttributeData attribute, out KeyValuePair<string, string> entry)
    {
        if (attribute.ConstructorArguments is [{ Value: string key }, var value] &&
            value.Kind != TypedConstantKind.Error &&
            (value.Value is string || value.IsNull))
        {
            entry = new(key, value.Value as string ?? "");
            return true;
        }
        entry = default;
        return false;
    }

    internal static ReferenceAssemblyMetadata ParseReferenceMetadata(
        string assemblyName, IEnumerable<KeyValuePair<string, string>> metadata)
    {
        var projectName = assemblyName;
        var rootNamespace = assemblyName;
        var domainLayout = "";
        var domain = "";
        var hasProjectName = false;
        var hasRootNamespace = false;
        var hasDomainLayout = false;
        var hasDomain = false;
        ReferenceAssemblyMetadata? invalidRoot = null;
        ReferenceAssemblyMetadata? invalidLayout = null;
        foreach (var (key, value) in metadata)
        {
            var property = key switch
            {
                ProjectNameMetadataKey => "MSBuildProjectName",
                RootNamespaceMetadataKey => RootNamespaceProperty,
                DomainLayoutMetadataKey => DomainLayoutProperty,
                DomainMetadataKey => DomainProperty,
                _ => null
            };
            if (property is null) continue;
            var conflict = property switch
            {
                "MSBuildProjectName" => hasProjectName && projectName != value,
                RootNamespaceProperty => hasRootNamespace && rootNamespace != value,
                DomainLayoutProperty => hasDomainLayout && domainLayout != value,
                DomainProperty => hasDomain && domain != value,
                _ => false
            };
            if (string.IsNullOrWhiteSpace(value) || conflict)
            {
                var error = new ReferenceAssemblyMetadata("", "", false, false, false, false, "", "", property,
                    conflict ? "contradictory" : "incomplete", conflict ? "reference-visible ownership fact" : "reference-visible project identity");
                if (property == "MSBuildProjectName") return error;
                // Support projects participate in naming checks and skip application layout checks.
                if (property == RootNamespaceProperty) invalidRoot ??= error;
                else invalidLayout ??= error;
                continue;
            }

            switch (property)
            {
                case "MSBuildProjectName":
                    hasProjectName = true;
                    projectName = value;
                    break;
                case RootNamespaceProperty:
                    hasRootNamespace = true;
                    rootNamespace = value;
                    break;
                case DomainLayoutProperty:
                    hasDomainLayout = true;
                    domainLayout = value;
                    break;
                case DomainProperty:
                    hasDomain = true;
                    domain = value;
                    break;
            }
        }
        if (!hasRootNamespace) rootNamespace = projectName;
        if (hasProjectName || hasRootNamespace || invalidRoot.HasValue || invalidLayout.HasValue)
        {
            var identity = Read(projectName);
            if (identity.Problem.Length > 0)
                return new("", "", false, false, false, false, "", "", "MSBuildProjectName", identity.Problem, ProjectNameFormat);
            if (identity.Role.Length > 0 && invalidRoot.HasValue) return invalidRoot.Value;
            if (identity.Role.Length > 0 && rootNamespace != projectName)
                return new("", "", false, false, false, false, "", "", RootNamespaceProperty,
                    "different from the project name", "root namespace equal to " + projectName);
            if (identity.AppliesApplicationConventions && invalidLayout.HasValue) return invalidLayout.Value;
        }
        return new(projectName, rootNamespace, hasProjectName, hasRootNamespace, hasDomainLayout, hasDomain, domainLayout, domain, "", "", "");
    }

    internal static string DtoFolder(string stem)
    {
        if (stem.Length > 1 && stem.EndsWith('y') && !"aeiouAEIOU".Contains(stem[^2]))
            return stem[..^1] + "ies";
        if (stem.EndsWith('s') || stem.EndsWith('x') || stem.EndsWith('z') ||
            stem.EndsWith("ch", StringComparison.Ordinal) || stem.EndsWith("sh", StringComparison.Ordinal))
            return stem + "es";
        return stem + "s";
    }

    internal static string EntityStem(string name) =>
        name.Length > "Entity".Length && name.EndsWith("Entity", StringComparison.Ordinal) ? name[..^"Entity".Length] : name;

    internal static string MetadataName(INamedTypeSymbol type)
    {
        var typeParts = new Stack<string>();
        INamespaceSymbol? outermostNamespace = null;
        for (var current = type; current is not null; current = current.ContainingType)
        {
            typeParts.Push(current.MetadataName);
            if (current.ContainingType is null) outermostNamespace = current.ContainingNamespace;
        }
        var namespaceParts = new Stack<string>();
        for (var ns = outermostNamespace; ns is { IsGlobalNamespace: false }; ns = ns.ContainingNamespace)
            namespaceParts.Push(ns.MetadataName);
        var qualifiedType = string.Join("+", typeParts);
        return namespaceParts.Count == 0 ? qualifiedType : string.Join(".", namespaceParts) + "." + qualifiedType;
    }

    internal static bool SameOwner(string leftDomain, string leftSubdomain, string rightDomain, string rightSubdomain) =>
        string.Equals(leftDomain, rightDomain, StringComparison.Ordinal) &&
        string.Equals(leftSubdomain, rightSubdomain, StringComparison.Ordinal);

    internal static bool MatchesOwnerAcrossLayers(OwnerIdentity left, OwnerIdentity right)
    {
        if (left.Module.Length != 0 && right.Module.Length != 0 && left.Module != right.Module) return false;
        return left.HasFolderDomain || right.HasFolderDomain || left.HasExplicitDomain || right.HasExplicitDomain
            ? SameOwner(left.Domain, left.Subdomain, right.Domain, right.Subdomain)
            : string.Equals(left.Subdomain, right.Subdomain, StringComparison.Ordinal);
    }

    internal static bool IsConventionalContextName(string contextName, string domain, string subdomain, bool hasFolderDomain)
    {
        const string suffix = "Context";
        if (!contextName.EndsWith(suffix, StringComparison.Ordinal) || contextName.Length <= suffix.Length) return false;
        var stem = contextName.AsSpan(0, contextName.Length - suffix.Length);
        if (stem.Equals(subdomain.AsSpan(), StringComparison.Ordinal)) return true;
        return hasFolderDomain && stem.Length == domain.Length + subdomain.Length &&
               stem.StartsWith(domain.AsSpan(), StringComparison.Ordinal) &&
               stem.EndsWith(subdomain.AsSpan(), StringComparison.Ordinal);
    }

    internal static (string Layout, string Domain, bool ExplicitDomain, string ErrorKey, string ErrorProblem, string ErrorRemedy)
        ParseDomainLayout(ProjectIdentity identity, string rawLayout, string rawDomain)
    {
        var layout = rawLayout.Length == 0 ? ProjectLayout : rawLayout;
        if (layout is not (ProjectLayout or FoldersLayout))
            return ("", "", false, DomainLayoutProperty, "malformed", "layout value of 'Project' or 'Folders'");
        if (layout == FoldersLayout)
            return rawDomain.Length > 0
                ? (FoldersLayout, "", false, DomainProperty, "contradictory with Folders layout", "project-level DrnDomain only with Project layout")
                : (FoldersLayout, "", false, "", "", "");
        var module = identity.Module;
        if (rawDomain.Length > 0)
        {
            if (module.Length > 0 && rawDomain != module)
                return (ProjectLayout, "", true, DomainProperty, "different from the project module", "domain matching " + module);
            return SyntaxFacts.IsValidIdentifier(rawDomain)
                ? (ProjectLayout, rawDomain, true, "", "", "")
                : (ProjectLayout, "", true, DomainProperty, "malformed", "valid identifier for project domain");
        }
        return (ProjectLayout, identity.DefaultDomain, module.Length > 0, "", "", "");
    }

    internal static ProjectIdentity Read(string name)
    {
        var parts = name.Split('.');
        var role = "";
        var position = -1;
        for (var index = 0; index < parts.Length; index++)
        {
            var candidate = RoleToken(parts[index]);
            if (candidate.Length == 0) continue;
            if (position >= 0) return new("", "", "", "ambiguous role tokens");
            position = index;
            role = candidate;
        }
        if (position < 0) return new("", "", "", "");
        if (position == 0 || parts.Length - position > 2 || !parts.All(IsProjectSegment))
            return new("", "", "", "outside the organization, layer and optional module naming convention");
        var organization = string.Join(".", parts, 0, position);
        var module = position + 1 == parts.Length ? "" : parts[^1];
        var support = parts.Any(part => part.ToUpperInvariant() is "FRAMEWORK" or "TEST" or "TESTS" or "TESTING" or
            "ANALYZER" or "ANALYZERS" or "CODEFIXES" or "GENERATOR" or "GENERATORS");
        return new(organization, role, module, "", support);
    }

    private static bool IsProjectSegment(string value) =>
        SyntaxFacts.IsValidIdentifier(value) && !value.StartsWith('@') && SyntaxFacts.GetKeywordKind(value) == SyntaxKind.None;

    private static string RoleToken(string part) => part.ToUpperInvariant() switch
    {
        "INFRA" => "Infra",
        "HOSTED" => "Hosted",
        "CONTRACT" => "Contract",
        "APPLICATION" => "Application",
        "DOMAIN" => "Domain",
        "SHAREDKERNEL" => "SharedKernel",
        "UTILS" => "Utils",
        _ => ""
    };
}
