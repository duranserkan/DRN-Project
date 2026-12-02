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
    internal const string ContextSuffix = "Context";
    internal const string DbContextSuffix = "DbContext";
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

    internal static bool IsMissingEntitySubdomain(string[] parts, int offset, bool isFoldersLayout, string typeName) =>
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
        string? projectName = null;
        string? rootNamespace = null;
        string? domainLayout = null;
        string? domain = null;
        ReferenceAssemblyMetadata? invalidRoot = null;
        ReferenceAssemblyMetadata? invalidLayout = null;
        foreach (var (key, value) in metadata)
        {
            var error = key switch
            {
                ProjectNameMetadataKey => ReadMetadataValue("MSBuildProjectName", value, ref projectName),
                RootNamespaceMetadataKey => ReadMetadataValue(RootNamespaceProperty, value, ref rootNamespace),
                DomainLayoutMetadataKey => ReadMetadataValue(DomainLayoutProperty, value, ref domainLayout),
                DomainMetadataKey => ReadMetadataValue(DomainProperty, value, ref domain),
                _ => null
            };
            if (error is null) continue;
            if (key == ProjectNameMetadataKey) return error.Value;
            if (key == RootNamespaceMetadataKey) invalidRoot ??= error;
            else invalidLayout ??= error;
        }
        var name = projectName ?? assemblyName;
        var result = new ReferenceAssemblyMetadata(name, rootNamespace ?? name, projectName is not null, rootNamespace is not null,
            domainLayout is not null, domain is not null, domainLayout ?? "", domain ?? "", "", "", "");
        return ValidateReferenceMetadata(result, invalidRoot, invalidLayout);
    }

    private static ReferenceAssemblyMetadata? ReadMetadataValue(string property, string value, ref string? previous)
    {
        if (previous is not null && previous != value)
            return new("", "", false, false, false, false, "", "", property, "contradictory", "reference-visible ownership fact");
        if (string.IsNullOrWhiteSpace(value))
            return new("", "", false, false, false, false, "", "", property, "incomplete", "reference-visible project identity");
        previous = value;
        return null;
    }

    private static ReferenceAssemblyMetadata ValidateReferenceMetadata(ReferenceAssemblyMetadata result,
        ReferenceAssemblyMetadata? invalidRoot, ReferenceAssemblyMetadata? invalidLayout)
    {
        if (!result.HasExplicitProjectName && !result.HasExplicitRootNamespace && invalidRoot is null && invalidLayout is null)
            return result;
        var identity = Read(result.ProjectName);
        if (identity.Problem.Length > 0)
            return new("", "", false, false, false, false, "", "", "MSBuildProjectName", identity.Problem, ProjectNameFormat);
        if (identity.Role.Length > 0 && invalidRoot.HasValue) return invalidRoot.Value;
        if (identity.Role.Length > 0 && result.RootNamespace != result.ProjectName)
            return new("", "", false, false, false, false, "", "", RootNamespaceProperty,
                "different from the project name", "root namespace equal to " + result.ProjectName);
        // Support projects participate in naming checks and skip application layout checks.
        if (identity.AppliesApplicationConventions && invalidLayout.HasValue) return invalidLayout.Value;
        return result;
    }

    internal static string EntityStem(string name) =>
        name.Length > "Entity".Length && name.EndsWith("Entity", StringComparison.Ordinal) ? name[..^"Entity".Length] : name;

    internal static string DtoStem(string name) =>
        name.Length > "Dto".Length && name.EndsWith("Dto", StringComparison.Ordinal) ? name[..^"Dto".Length] : name;

    internal static string MetadataName(INamedTypeSymbol type)
    {
        if (type.ContainingType is null && type.ContainingNamespace is null or { IsGlobalNamespace: true })
            return type.MetadataName;

        var length = 0;
        INamespaceSymbol? outermostNamespace = null;
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (length > 0) length++;
            length += current.MetadataName.Length;
            if (current.ContainingType is null) outermostNamespace = current.ContainingNamespace;
        }
        for (var ns = outermostNamespace; ns is { IsGlobalNamespace: false }; ns = ns.ContainingNamespace)
            length += ns.MetadataName.Length + 1;

        return string.Create(length, (Type: type, Namespace: outermostNamespace), WriteMetadataName);
    }

    private static void WriteMetadataName(Span<char> span, (INamedTypeSymbol Type, INamespaceSymbol? Namespace) state)
    {
        var position = span.Length;
        for (var current = state.Type; current is not null; current = current.ContainingType)
        {
            if (position < span.Length) span[--position] = '+';
            var segment = current.MetadataName;
            position -= segment.Length;
            segment.AsSpan().CopyTo(span[position..]);
        }
        for (var ns = state.Namespace; ns is { IsGlobalNamespace: false }; ns = ns.ContainingNamespace)
        {
            span[--position] = '.';
            var segment = ns.MetadataName;
            position -= segment.Length;
            segment.AsSpan().CopyTo(span[position..]);
        }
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

    internal static bool HasContextSuffix(string contextName) =>
        contextName.Length > ContextSuffix.Length && contextName.EndsWith(ContextSuffix, StringComparison.Ordinal);

    internal static bool IsConventionalContextName(string contextName, string domain, string subdomain, bool hasFolderDomain)
    {
        if (!HasContextSuffix(contextName)) return false;
        var stem = contextName.AsSpan(0, contextName.Length - ContextSuffix.Length);
        if (MatchesContextOwnerStem(stem, domain, subdomain, hasFolderDomain)) return true;
        return contextName.Length > DbContextSuffix.Length && contextName.EndsWith(DbContextSuffix, StringComparison.Ordinal) &&
               MatchesContextOwnerStem(contextName.AsSpan(0, contextName.Length - DbContextSuffix.Length), domain, subdomain, hasFolderDomain);
    }

    internal static string ContextStem(string contextName)
    {
        if (contextName.Length > DbContextSuffix.Length && contextName.EndsWith(DbContextSuffix, StringComparison.Ordinal))
            return contextName[..^DbContextSuffix.Length];
        if (contextName.Length > ContextSuffix.Length && contextName.EndsWith(ContextSuffix, StringComparison.Ordinal))
            return contextName[..^ContextSuffix.Length];
        return contextName;
    }

    private static bool MatchesContextOwnerStem(ReadOnlySpan<char> stem, string domain, string subdomain, bool hasFolderDomain) =>
        stem.Equals(subdomain.AsSpan(), StringComparison.Ordinal) ||
        hasFolderDomain && stem.Length == domain.Length + subdomain.Length &&
        stem.StartsWith(domain.AsSpan(), StringComparison.Ordinal) &&
        stem.EndsWith(subdomain.AsSpan(), StringComparison.Ordinal);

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
        var support = false;
        for (var index = 0; index < parts.Length; index++)
        {
            if (IsSupportSegment(parts[index])) { support = true; break; }
        }
        return new(organization, role, module, "", support);
    }

    private static bool IsProjectSegment(string value) =>
        SyntaxFacts.IsValidIdentifier(value) && !value.StartsWith('@') && SyntaxFacts.GetKeywordKind(value) == SyntaxKind.None;

    private static bool IsSupportSegment(string part) =>
        part.Equals("Framework", StringComparison.OrdinalIgnoreCase) ||
        part.Equals("Test", StringComparison.OrdinalIgnoreCase) ||
        part.Equals("Tests", StringComparison.OrdinalIgnoreCase) ||
        part.Equals("Testing", StringComparison.OrdinalIgnoreCase) ||
        part.Equals("Analyzer", StringComparison.OrdinalIgnoreCase) ||
        part.Equals("Analyzers", StringComparison.OrdinalIgnoreCase) ||
        part.Equals("CodeFixes", StringComparison.OrdinalIgnoreCase) ||
        part.Equals("Generator", StringComparison.OrdinalIgnoreCase) ||
        part.Equals("Generators", StringComparison.OrdinalIgnoreCase);

    private static string RoleToken(string part)
    {
        if (part.Equals("Infra", StringComparison.OrdinalIgnoreCase)) return "Infra";
        if (part.Equals("Hosted", StringComparison.OrdinalIgnoreCase)) return "Hosted";
        if (part.Equals("Contract", StringComparison.OrdinalIgnoreCase)) return "Contract";
        if (part.Equals("Application", StringComparison.OrdinalIgnoreCase)) return "Application";
        if (part.Equals("Domain", StringComparison.OrdinalIgnoreCase)) return "Domain";
        if (part.Equals("SharedKernel", StringComparison.OrdinalIgnoreCase)) return "SharedKernel";
        if (part.Equals("Utils", StringComparison.OrdinalIgnoreCase)) return "Utils";
        return "";
    }
}
