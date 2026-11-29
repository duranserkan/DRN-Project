namespace DRN.Framework.SharedKernel.Analyzers.Conventions;

internal static class ConventionSubdomainAliasAnalysis
{
    internal static void Analyze(ConventionFacts facts)
    {
        var aliases = facts.SubdomainAliases;
        if (aliases.Count == 0 || facts.Project.DomainLayout.Length == 0) return;

        var foldersLayout = facts.Project.DomainLayout == ConventionProject.FoldersLayout;
        foreach (var type in facts.Types)
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            AnalyzeType(facts, type, foldersLayout);
        }
    }

    private static void AnalyzeType(ConventionFacts facts, INamedTypeSymbol type, bool foldersLayout)
    {
        var namespaceIssue = DescribeNamespaceAlias(facts, type, foldersLayout);
        foreach (var part in type.DeclaringSyntaxReferences)
        {
            var tree = part.SyntaxTree;
            if (facts.IsGenerated(tree)) continue;
            var folderIssue = DescribeFolderAlias(facts, tree, foldersLayout);
            if (folderIssue is null && namespaceIssue is null) continue;
            var issue = folderIssue is not null && namespaceIssue is not null
                ? folderIssue + " and " + namespaceIssue : folderIssue ?? namespaceIssue!;
            ConventionBoundaryAnalysis.Report(facts, ConventionDiagnosticDescriptors.SubdomainAlias, type,
                ConventionBoundaryAnalysis.PartLocation(type, part, facts.Cancellation), type.Name, issue);
        }
    }

    [SuppressMessage("SonarQube", "S3267", Justification = "Iterating DeclaringSyntaxReferences directly avoids allocating a projection iterator for each alias check.")]
    internal static bool HasAliasedDestination(ConventionFacts facts, INamedTypeSymbol type)
    {
        if (facts.SubdomainAliases.Count == 0 || facts.Project.DomainLayout.Length == 0) return false;
        var foldersLayout = facts.Project.DomainLayout == ConventionProject.FoldersLayout;
        if (DescribeNamespaceAlias(facts, type, foldersLayout) is not null) return true;
        foreach (var part in type.DeclaringSyntaxReferences)
        {
            var tree = part.SyntaxTree;
            if (!facts.IsGenerated(tree) && DescribeFolderAlias(facts, tree, foldersLayout) is not null) return true;
        }
        return false;
    }

    private static readonly Dictionary<string, string> EmptyAliases = new(0, StringComparer.Ordinal);

    private static string? DescribeNamespaceAlias(ConventionFacts facts, INamedTypeSymbol type, bool foldersLayout)
    {
        var role = facts.Role(type);
        var prefix = role.Namespace + ".";
        var ns = facts.NamespaceName(type.ContainingNamespace);
        return ns.StartsWith(prefix, StringComparison.Ordinal)
            ? DescribeAlias(facts.SubdomainAliasLookup, role.Role, ns.AsSpan(prefix.Length), '.', foldersLayout, "namespace") : null;
    }

    private static string? DescribeFolderAlias(ConventionFacts facts, SyntaxTree tree, bool foldersLayout)
    {
        if (facts.HasInvalidPath(tree) || facts.LogicalDirectory(tree) is not { } placement) return null;
        var directory = facts.ResolveDirectoryRole(placement.Directory);
        return DescribeAlias(facts.SubdomainAliasLookup, directory.Role, directory.RelativeDirectory, '/', foldersLayout, "folder");
    }

    internal static Dictionary<string, string> ReadAliases(ConventionFacts facts)
    {
        var mappings = facts.Records.Where(input => input.Kind == ConventionInputSyntax.SubdomainAliasKind).ToArray();
        if (mappings.Length == 0) return EmptyAliases;
        var aliasNames = mappings.Select(input => input.Identity).ToHashSet(StringComparer.Ordinal);
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var input in mappings)
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            var subdomain = input.Get(ConventionInputSyntax.SubdomainField);
            if (!ConventionInputSyntax.IsSubdomainAlias(input.Identity, subdomain) || aliasNames.Contains(subdomain))
                facts.Diagnostics.Add(ConventionProject.InputIssue(input.Identity, "invalid subdomain alias",
                    "single identifier mapped directly to a canonical subdomain", input.Location));
            else
                aliases[input.Identity] = subdomain;
        }
        return aliases.Count == 0 ? EmptyAliases : aliases;
    }

    private static string? DescribeAlias(Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> aliases,
        string role, ReadOnlySpan<char> path, char separator, bool foldersLayout, string origin)
    {
        var container = ConventionArchitecture.SubdomainContainer(role);
        if (container is null) return null;
        if (container.Length > 0)
        {
            var containerEnd = path.IndexOf(separator);
            if (containerEnd < 0 || !path[..containerEnd].SequenceEqual(container.AsSpan())) return null;
            path = path[(containerEnd + 1)..];
        }
        if (foldersLayout)
        {
            var domainEnd = path.IndexOf(separator);
            if (domainEnd < 0) return null;
            path = path[(domainEnd + 1)..];
        }
        var end = path.IndexOf(separator);
        var root = end < 0 ? path : path[..end];
        return aliases.TryGetValue(root, out var canonical) ? $"{origin} '{root}' should be '{canonical}'" : null;
    }
}
