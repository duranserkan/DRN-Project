using System.Diagnostics.CodeAnalysis;
using DRN.Framework.SharedKernel.Analyzers.Conventions;
using DRN.Framework.SharedKernel.Analyzers.Shared;

namespace DRN.Framework.SharedKernel.CodeFixes;

internal static class CodeFixSymbolFacts
{
    internal static bool HasGlobalReference(Project project, ProjectId targetId) =>
        project.ProjectReferences.Any(reference => reference.ProjectId == targetId &&
            (reference.Aliases.IsEmpty || reference.Aliases.Contains("global", StringComparer.Ordinal)));

    internal static bool Same(INamedTypeSymbol? left, INamedTypeSymbol? right) => left is not null && right is not null &&
        SymbolEqualityComparer.Default.Equals(left.OriginalDefinition, right.OriginalDefinition);

    internal static bool IsOpen(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
            if (current.TypeParameters.Length != 0) return true;
        return false;
    }

    internal static bool IsPublicType(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
            if (current.DeclaredAccessibility != Accessibility.Public) return false;
        return true;
    }

    internal static IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol? type)
    {
        for (var current = type; current is not null; current = current.BaseType) yield return current;
    }

    internal static IEnumerable<INamedTypeSymbol> NonObjectBases(INamedTypeSymbol? type)
    {
        for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
            yield return current;
    }

    internal static bool Inherits(INamedTypeSymbol type, INamedTypeSymbol? target) =>
        Bases(type).Any(current => Same(current, target));

    internal static IEnumerable<INamedTypeSymbol> Types(INamespaceOrTypeSymbol container, CancellationToken token)
    {
        var pending = new Stack<INamespaceOrTypeSymbol>();
        pending.Push(container);
        while (pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            foreach (var member in current.GetMembers())
            {
                token.ThrowIfCancellationRequested();
                if (member is INamedTypeSymbol type) yield return type;
                if (member is INamespaceOrTypeSymbol nested) pending.Push(nested);
            }
        }
    }

    internal static string MetadataName(INamedTypeSymbol type) => ConventionNames.MetadataName(type);

    internal static string EscapeIdentifier(string name) =>
        SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;

    internal static string EscapeMarkdown(string? value) => (value ?? "<unavailable metadata>")
        .Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal).Replace("\r", "&#13;", StringComparison.Ordinal)
        .Replace("\n", "&#10;", StringComparison.Ordinal).Replace("\\", "&#92;", StringComparison.Ordinal)
        .Replace("`", "&#96;", StringComparison.Ordinal).Replace("[", "&#91;", StringComparison.Ordinal)
        .Replace("]", "&#93;", StringComparison.Ordinal).Replace("*", "&#42;", StringComparison.Ordinal)
        .Replace("_", "&#95;", StringComparison.Ordinal);

    internal static async Task<bool> ArePartsEditableAsync(Project project, INamedTypeSymbol type,
        bool rejectSpanErrors, CancellationToken token)
    {
        foreach (var reference in type.DeclaringSyntaxReferences)
        {
            token.ThrowIfCancellationRequested();
            var document = project.GetDocument(reference.SyntaxTree);
            if (document is null || !await IsEditablePartAsync(document, reference, rejectSpanErrors, token))
                return false;
        }
        return true;
    }

    internal static async Task<Document?> ResolveEditableHomeAsync(Project project, INamedTypeSymbol type,
        bool rejectSpanErrors, CancellationToken token, bool handwrittenOnly = false)
    {
        Document? home = null;
        string? homeDirectory = null;
        foreach (var reference in type.DeclaringSyntaxReferences)
        {
            token.ThrowIfCancellationRequested();
            if (handwrittenOnly && GeneratedSource.IsGenerated(reference.SyntaxTree, project.CompilationOptions,
                    project.AnalyzerOptions.AnalyzerConfigOptionsProvider, token)) continue;
            var document = project.GetDocument(reference.SyntaxTree);
            if (document?.FilePath is null || !CodeFixDestinationGuard.TryFullPath(document.FilePath, out var fullPath) ||
                !await IsEditablePartAsync(document, reference, rejectSpanErrors, token))
                return null;
            var directory = Path.GetDirectoryName(fullPath);
            if (home is not null && !string.Equals(homeDirectory, directory, ConventionGenerationPreflight.RootComparison))
                return null;
            homeDirectory = directory;
            home = document;
        }
        return home;
    }

    internal static bool HasLogicalHome(Project project, INamedTypeSymbol type, string directory,
        CompilationUnitSyntax inputs, CancellationToken token, bool handwrittenOnly = false)
    {
        var comparer = StringComparer.FromComparison(ConventionGenerationPreflight.RootComparison);
        var sourcePaths = new HashSet<string>(comparer);
        var needsPhysicalHome = new HashSet<string>(comparer);
        var references = type.DeclaringSyntaxReferences;
        for (var index = 0; index < references.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var tree = references[index].SyntaxTree;
            if (handwrittenOnly && GeneratedSource.IsGenerated(tree, project.CompilationOptions,
                    project.AnalyzerOptions.AnalyzerConfigOptionsProvider, token)) continue;
            var document = project.GetDocument(tree);
            if (document is null || document.Folders.Count > 0 && string.Join("/", document.Folders) != directory) return false;
            var path = NormalizeSourcePath(tree.FilePath);
            sourcePaths.Add(path);
            if (document.Folders.Count == 0) needsPhysicalHome.Add(path);
        }
        return sourcePaths.Count > 0 &&
            ApplyLogicalPathInputs(inputs, directory, sourcePaths, needsPhysicalHome, token) &&
            PhysicalHomesMatch(project, directory, needsPhysicalHome);
    }

    private static bool ApplyLogicalPathInputs(CompilationUnitSyntax inputs, string directory,
        HashSet<string> sourcePaths, HashSet<string> needsPhysicalHome, CancellationToken token)
    {
        foreach (var attribute in inputs.AttributeLists.SelectMany(list => list.Attributes))
        {
            token.ThrowIfCancellationRequested();
            if (ConventionInputSyntax.Kind(attribute) != ConventionInputSyntax.PathKind) continue;
            var arguments = attribute.ArgumentList!.Arguments;
            var sourcePath = NormalizeSourcePath(ConventionInputSyntax.String(arguments[0].Expression, token)!);
            if (!sourcePaths.Contains(sourcePath)) continue;
            if (!TryReadSingleOptionalField(arguments, ConventionInputSyntax.LogicalPathField, token, out var logical)) return false;
            logical = logical.Replace('\\', '/');
            var separator = logical.LastIndexOf('/');
            if (separator < 0 || logical[..separator] != directory) return false;
            needsPhysicalHome.Remove(sourcePath);
        }
        return true;
    }

    private static bool PhysicalHomesMatch(Project project, string directory, HashSet<string> needsPhysicalHome)
    {
        if (needsPhysicalHome.Count == 0) return true;
        if (project.FilePath is null || !CodeFixDestinationGuard.TryFullPath(project.FilePath, out var projectPath) ||
            Path.GetDirectoryName(projectPath) is not { } root) return false;
        return needsPhysicalHome.All(path => Path.IsPathFullyQualified(path) &&
            Path.GetDirectoryName(path) is { } parent &&
            Path.GetRelativePath(root, parent).Replace('\\', '/') == directory);
    }

    private static string NormalizeSourcePath(string path) =>
        (Path.IsPathFullyQualified(path) && CodeFixDestinationGuard.TryFullPath(path, out var full) ? full : path)
        .Replace('\\', '/');

    private static async Task<bool> IsEditablePartAsync(Document document, SyntaxReference reference, bool rejectSpanErrors,
        CancellationToken token)
    {
        if (document.GetLinkedDocumentIds().Length != 0 ||
            await ClassificationEdit.FindEditableRoot(document, reference.Span.Start, token) is null) return false;
        if (!rejectSpanErrors) return true;
        var model = await document.GetSemanticModelAsync(token);
        return model is not null && !model.GetDiagnostics(reference.Span, token).Any(item => item.Severity == DiagnosticSeverity.Error);
    }

    [SuppressMessage("SonarQube", "S3267", Justification = "Inspect matching members directly without a filtered sequence or captured predicate per base type.")]
    internal static bool DefaultDiscovery(INamedTypeSymbol context, Compilation compilation, CancellationToken token = default)
    {
        var drn = compilation.GetTypeByMetadataName("DRN.Framework.EntityFramework.Context.DrnContext`1");
        var identity = compilation.GetTypeByMetadataName("DRN.Framework.EntityFramework.Context.Identity.DrnContextIdentity`2");
        for (var current = context; current is not null; current = current.BaseType)
        {
            token.ThrowIfCancellationRequested();
            if (Same(current, drn) || Same(current, identity)) return true;
            foreach (var member in current.GetMembers("OnModelCreating"))
                if (member is IMethodSymbol method && !ForwardsSingleBaseOnModelCreating(method, compilation, token)) return false;
        }
        return false;
    }

    private static bool ForwardsSingleBaseOnModelCreating(IMethodSymbol method, Compilation compilation, CancellationToken token)
    {
        if (method.OverriddenMethod is null || method.Parameters.Length != 1 || method.DeclaringSyntaxReferences.Length != 1 ||
            method.DeclaringSyntaxReferences[0].GetSyntax(token) is not MethodDeclarationSyntax declaration ||
            !compilation.ContainsSyntaxTree(declaration.SyntaxTree)) return false;
        var expression = declaration.ExpressionBody?.Expression ??
            (declaration.Body?.Statements is { Count: 1 } statements && statements[0] is ExpressionStatementSyntax statement
                ? statement.Expression : null);
        if (expression is not InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax },
                ArgumentList.Arguments.Count: 1
            } invocation) return false;
        var model = compilation.GetSemanticModel(declaration.SyntaxTree);
        return SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(invocation, token).Symbol, method.OverriddenMethod) &&
               SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(invocation.ArgumentList.Arguments[0].Expression, token).Symbol,
                   method.Parameters[0]);
    }

    internal static bool UsesSubdomainAlias(CompilationUnitSyntax root, string subdomain, CancellationToken token)
    {
        foreach (var attribute in root.AttributeLists.SelectMany(list => list.Attributes))
        {
            token.ThrowIfCancellationRequested();
            if (ConventionInputSyntax.Kind(attribute) == ConventionInputSyntax.SubdomainAliasKind &&
                ConventionInputSyntax.String(attribute.ArgumentList!.Arguments[0].Expression, token) == subdomain)
                return true;
        }
        return false;
    }

    internal static bool ValidNamespace(string ns) =>
        !string.IsNullOrEmpty(ns) && ns.Split('.').All(ConventionGenerationPreflight.ValidNamespaceSegment);

    internal static bool TryReadSingleOptionalField(SeparatedSyntaxList<AttributeArgumentSyntax> arguments,
        string name, CancellationToken token, out string value)
    {
        value = "";
        var found = false;
        foreach (var argument in arguments)
        {
            if (argument.NameEquals?.Name.Identifier.ValueText != name) continue;
            if (found || ConventionInputSyntax.String(argument.Expression, token) is not { } parsed) return false;
            value = parsed;
            found = true;
        }
        return true;
    }

    internal static OwnerIdentity? ResolveNamespaceOwnerKey(INamedTypeSymbol type, string rootNamespace,
        ConventionGenerationPreflight.ProjectLayout layout)
    {
        if (!layout.Valid || type.ContainingNamespace.IsGlobalNamespace || rootNamespace.Length == 0) return null;
        var ns = type.ContainingNamespace.ToDisplayString();
        if (!ns.StartsWith(rootNamespace + ".", StringComparison.Ordinal)) return null;
        return ResolveOwnerKey(type, ns[(rootNamespace.Length + 1)..].Split('.'), layout);
    }

    internal static OwnerIdentity? ResolveSourceOwner(Project project, INamedTypeSymbol type,
        ConventionGenerationPreflight.ProjectMetadata projectInfo, CompilationUnitSyntax inputs, CancellationToken token,
        string? fallbackSuffix = null)
    {
        var ns = type.ContainingNamespace.ToDisplayString();
        var suffix = ns.StartsWith(projectInfo.Namespace + ".", StringComparison.Ordinal)
            ? ns[(projectInfo.Namespace.Length + 1)..] : fallbackSuffix;
        if (suffix is null) return null;
        var owner = ResolveSuffixOwnerKey(type, suffix, projectInfo.Layout);
        if (owner is null || UsesSubdomainAlias(inputs, owner.Subdomain, token)) return null;
        return HasLogicalHome(project, type, suffix.Replace('.', '/'), inputs, token, handwrittenOnly: true) ? owner : null;
    }

    internal static OwnerIdentity? ResolveDatabaseOwner(INamedTypeSymbol context, string rootNamespace,
        ConventionGenerationPreflight.ProjectLayout layout)
    {
        var databaseRoot = rootNamespace + "." + ConventionNames.Databases;
        var owner = ResolveNamespaceOwnerKey(context, databaseRoot, layout);
        return owner is not null && context.ContainingNamespace.ToDisplayString() == databaseRoot + "." + owner.NamespacePrefix
            ? owner : null;
    }

    internal static OwnerIdentity? ResolveSuffixOwnerKey(INamedTypeSymbol type, string suffix,
        ConventionGenerationPreflight.ProjectLayout layout) =>
        layout.Valid ? ResolveOwnerKey(type, suffix.Split('.'), layout) : null;

    private static OwnerIdentity? ResolveOwnerKey(INamedTypeSymbol type, string[] parts,
        ConventionGenerationPreflight.ProjectLayout layout)
    {
        if (ConventionNames.IsMissingEntitySubdomain(parts, 0, layout.IsFoldersLayout, type.Name) &&
            Bases(type).Any(current => MetadataName(current) == "DRN.Framework.SharedKernel.Domain.SourceKnownEntity"))
            return null;
        if (ConventionNames.InferNamespaceOwner(parts, 0, layout.IsFoldersLayout, layout.DefaultDomain) is not { } owner)
            return null;
        if (!ConventionGenerationPreflight.ValidNamespaceSegment(owner.Subdomain) ||
            owner.HasFolderDomain && !ConventionGenerationPreflight.ValidNamespaceSegment(owner.Domain))
            return null;
        return new(owner.Domain, owner.Subdomain, owner.HasFolderDomain, layout.Module);
    }

}
