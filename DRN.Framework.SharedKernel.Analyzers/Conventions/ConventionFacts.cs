using DRN.Framework.SharedKernel.Analyzers.Conventions.Projections;
using Microsoft.CodeAnalysis.CSharp;

namespace DRN.Framework.SharedKernel.Analyzers.Conventions;

// Represents resolved ownership identity by (AssemblyName, Domain, Subdomain) and project layout metadata.
internal sealed record ConventionOwner(string AssemblyName, string Domain, string Subdomain, string Role, string RoleNamespace,
    bool HasFolderDomain = false, string Module = "") : ConventionNames.OwnerIdentity(Domain, Subdomain, HasFolderDomain, Module)
{
    internal string DisplayName => HasFolderDomain ? Domain + "/" + Subdomain : Subdomain;
}

internal sealed partial class ConventionFacts
{
    private readonly Dictionary<SyntaxTree, SemanticModel> _semanticModels = [];
    private readonly Dictionary<SyntaxTree, bool> _generatedTrees = [];
    private readonly Dictionary<IAssemblySymbol, ImmutableArray<KeyValuePair<string, string>>> _assemblyMetadata = [with(SymbolEqualityComparer.Default)];
    private readonly Dictionary<INamedTypeSymbol, bool> _subdomainBoundaries = [with(SymbolEqualityComparer.Default)];
    private readonly Dictionary<SyntaxTree, string?> _directories = [];
    private HashSet<string>? _logicalPaths;
    private ConventionInput[]? _referenceInputs;
    internal ConventionInput[] ReferenceInputs => _referenceInputs ??= Records.Where(record => record.Kind == ConventionInputSyntax.ReferenceKind).ToArray();
    private Dictionary<string, PortableExecutableReference>? _portableExecutableReferences;
    internal IReadOnlyDictionary<string, PortableExecutableReference> PortableExecutableReferences =>
        _portableExecutableReferences ??= BuildPortableExecutableReferences();
    private readonly Dictionary<INamespaceSymbol, string> _namespaceNames = [with(SymbolEqualityComparer.Default)];
    private readonly Dictionary<ISymbol, Location> _locations = [with(SymbolEqualityComparer.Default)];
    private readonly Dictionary<IAssemblySymbol, (string Role, string Namespace)> _assemblyRoles = [with(SymbolEqualityComparer.Default)];
    private readonly Dictionary<IAssemblySymbol, ConventionProject?> _referenceProjects = [with(SymbolEqualityComparer.Default)];
    private readonly Dictionary<IAssemblySymbol, HashSet<IAssemblySymbol>> _reachableAssemblies = [with(SymbolEqualityComparer.Default)];
    private readonly Dictionary<INamedTypeSymbol, ConventionOwner?> _owners = [with(SymbolEqualityComparer.Default)];
    private readonly Dictionary<string, ConventionInput> _paths = [with(StringComparer.Ordinal)];
    private readonly HashSet<string> _invalidPaths = [with(StringComparer.Ordinal)];
    private readonly Dictionary<ISymbol, HashSet<ISymbol>> _incompleteContracts = [with(SymbolEqualityComparer.Default)];
    private readonly Dictionary<INamedTypeSymbol, ImmutableArray<ISymbol>> _publicContractMembers = [with(SymbolEqualityComparer.Default)];
    private readonly Dictionary<INamedTypeSymbol, ImmutableArray<ISymbol>> _publicTransportMembers = [with(SymbolEqualityComparer.Default)];
    private readonly Dictionary<INamedTypeSymbol, ImmutableArray<(int StatusCode, ITypeSymbol Type)>> _controllerProducesResponseTypes = [with(SymbolEqualityComparer.Default)];
    private readonly Dictionary<IMethodSymbol, ImmutableArray<(int StatusCode, ITypeSymbol? Type)>> _methodProducesResponseTypes = [with(SymbolEqualityComparer.Default)];
    private readonly Dictionary<(INamedTypeSymbol Owner, IMethodSymbol Method), ImmutableArray<ITypeSymbol>> _mergedProducesResponseTypes = [with(SymbolPairComparer.Instance)];
    private readonly HashSet<ITypeSymbol>[] _cleanPublicShapeTypes =
    [
        [with(SymbolEqualityComparer.Default)],
        [with(SymbolEqualityComparer.Default)],
        [with(SymbolEqualityComparer.Default)]
    ];
    private bool? _hasGlobalResponseAlias;
    private readonly Dictionary<SyntaxTree, bool> _treeHasResponseAlias = [];
    private bool _hasIncompleteInventory;
    private bool _hasInvalidFolderInput;
    private ProjectionFactCache? _projectionFacts;

    internal ConventionFacts(Compilation compilation, ConventionProject project, ConventionInputs inputs,
        AnalyzerConfigOptionsProvider options, CancellationToken cancellation)
    {
        Compilation = compilation;
        Project = project;
        Inputs = inputs;
        Options = options;
        Cancellation = cancellation;
        Symbols = new(compilation);
        Types = ConventionSymbols.SourceTypes(compilation, cancellation);
        Diagnostics.AddRange(project.Diagnostics);
        Diagnostics.AddRange(inputs.Diagnostics);
        PrepareInputs();
        var aliases = ConventionSubdomainAliasAnalysis.ReadAliases(this);
        SubdomainAliases = aliases;
        SubdomainAliasLookup = aliases.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    internal Compilation Compilation { get; }
    internal ConventionProject Project { get; }
    internal ConventionInputs Inputs { get; }
    internal AnalyzerConfigOptionsProvider Options { get; }
    internal CancellationToken Cancellation { get; }
    internal ConventionSymbols Symbols { get; }
    internal ImmutableArray<INamedTypeSymbol> Types { get; }
    internal List<Diagnostic> Diagnostics { get; } = [];
    internal List<ConventionInput> Records { get; } = [];
    internal IReadOnlyDictionary<string, string> SubdomainAliases { get; }
    internal Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> SubdomainAliasLookup { get; }
    internal Dictionary<INamedTypeSymbol, ConventionPersistenceAnalysis.ContextModel> ContextModels { get; } = [with(SymbolEqualityComparer.Default)];
    internal Dictionary<IMethodSymbol, bool> DefaultModelScans { get; } = [with(SymbolEqualityComparer.Default)];
    internal Dictionary<INamedTypeSymbol, ConventionRegistrationAnalysis.LifetimeAnalysis> Lifetimes { get; } = [with(SymbolEqualityComparer.Default)];

    internal bool IsLocal(INamedTypeSymbol type) => SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, Compilation.Assembly);

    internal void MarkIncompleteInventory() => _hasIncompleteInventory = true;

    internal bool HasInvalidFolderStructureInputs() =>
        _hasIncompleteInventory ||
        _hasInvalidFolderInput ||
        _invalidPaths.Count > 0 ||
        Project.Diagnostics.Any(diagnostic => diagnostic.Descriptor == ConventionDiagnosticDescriptors.InvalidInput) ||
        Inputs.Diagnostics.Any(diagnostic => diagnostic.Descriptor == ConventionDiagnosticDescriptors.InvalidInput);

    internal void ReportIncompleteContract(ISymbol reportingSymbol, ISymbol member, Location location)
    {
        if (!_incompleteContracts.TryGetValue(reportingSymbol, out var members))
        {
            members = [with(SymbolEqualityComparer.Default)];
            _incompleteContracts.Add(reportingSymbol, members);
        }
        if (members.Add(member))
            Diagnostics.Add(Diagnostic.Create(ConventionDiagnosticDescriptors.IncompleteContract, location,
                ConventionBoundaryAnalysis.Properties(reportingSymbol), member.ToDisplayString()));
    }

    internal Stack<ITypeSymbol> PublicShapePending { get; } = [];
    internal HashSet<ITypeSymbol> PublicShapeVisited { get; } = [with(SymbolEqualityComparer.Default)];
    internal Dictionary<INamedTypeSymbol, INamedTypeSymbol> PublicShapeExposures { get; } = [with(SymbolEqualityComparer.Default)];
    internal ProjectionFactCache ProjectionFacts => _projectionFacts ??= new(this);

    internal HashSet<ITypeSymbol> CleanPublicShapeTypes(PublicShapeRule rule) => _cleanPublicShapeTypes[(int)rule];

    internal ImmutableArray<ISymbol> GetOrAddPublicMembers(INamedTypeSymbol type, bool transport,
        Func<ConventionFacts, INamedTypeSymbol, bool, ImmutableArray<ISymbol>> factory)
    {
        Cancellation.ThrowIfCancellationRequested();
        var cache = transport ? _publicTransportMembers : _publicContractMembers;
        if (cache.TryGetValue(type, out var cached)) return cached;
        var members = factory(this, type, transport);
        Cancellation.ThrowIfCancellationRequested();
        cache.Add(type, members);
        return members;
    }

    internal ImmutableArray<(int StatusCode, ITypeSymbol Type)> GetOrAddControllerProducesResponseTypes(
        INamedTypeSymbol controller, Func<ConventionFacts, INamedTypeSymbol, ImmutableArray<(int StatusCode, ITypeSymbol Type)>> factory)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (_controllerProducesResponseTypes.TryGetValue(controller, out var cached)) return cached;
        var entries = factory(this, controller);
        Cancellation.ThrowIfCancellationRequested();
        _controllerProducesResponseTypes.Add(controller, entries);
        return entries;
    }

    internal ImmutableArray<(int StatusCode, ITypeSymbol? Type)> GetOrAddMethodProducesResponseTypes(
        IMethodSymbol method, Func<ConventionFacts, IMethodSymbol, ImmutableArray<(int StatusCode, ITypeSymbol? Type)>> factory)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (_methodProducesResponseTypes.TryGetValue(method, out var cached)) return cached;
        var entries = factory(this, method);
        Cancellation.ThrowIfCancellationRequested();
        _methodProducesResponseTypes.Add(method, entries);
        return entries;
    }

    internal ImmutableArray<ITypeSymbol> GetOrAddMergedProducesResponseTypes(
        INamedTypeSymbol controller, IMethodSymbol method,
        Func<ConventionFacts, INamedTypeSymbol, IMethodSymbol, ImmutableArray<ITypeSymbol>> factory)
    {
        Cancellation.ThrowIfCancellationRequested();
        var key = (controller, method);
        if (_mergedProducesResponseTypes.TryGetValue(key, out var cached)) return cached;
        var entries = factory(this, controller, method);
        Cancellation.ThrowIfCancellationRequested();
        _mergedProducesResponseTypes.Add(key, entries);
        return entries;
    }

    internal bool HasResponseUsingAlias(SyntaxTree tree)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (HasGlobalResponseAlias()) return true;
        if (_treeHasResponseAlias.TryGetValue(tree, out var cached)) return cached;
        var result = TreeHasResponseAlias(tree, Cancellation);
        Cancellation.ThrowIfCancellationRequested();
        _treeHasResponseAlias.Add(tree, result);
        return result;
    }

    private bool HasGlobalResponseAlias()
    {
        Cancellation.ThrowIfCancellationRequested();
        if (_hasGlobalResponseAlias is { } cached) return cached;
        var result = AnyGlobalResponseAlias(Compilation, Cancellation);
        Cancellation.ThrowIfCancellationRequested();
        _hasGlobalResponseAlias = result;
        return result;
    }

    [SuppressMessage("SonarQube", "S3267", Justification = "Iterating SyntaxList Usings directly avoids boxing the struct list and allocating a predicate delegate per syntax tree.")]
    private bool AnyGlobalResponseAlias(Compilation compilation, CancellationToken cancellation)
    {
        foreach (var tree in compilation.SyntaxTrees)
        {
            cancellation.ThrowIfCancellationRequested();
            if (tree.GetRoot(cancellation) is not CompilationUnitSyntax root) continue;
            foreach (var directive in root.Usings)
            {
                if (directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) && IsResponseAlias(directive))
                    return true;
            }
        }
        return false;
    }

    private bool TreeHasResponseAlias(SyntaxTree tree, CancellationToken cancellation)
    {
        if (tree.GetRoot(cancellation) is not CompilationUnitSyntax root) return false;
        foreach (var node in root.DescendantNodes(static current =>
                     current is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax))
        {
            cancellation.ThrowIfCancellationRequested();
            if (node is UsingDirectiveSyntax directive && IsResponseAlias(directive))
                return true;
        }
        return false;
    }

    private bool IsResponseAlias(UsingDirectiveSyntax directive) =>
        directive.Alias is not null &&
        !directive.Alias.Name.Identifier.ValueText.EndsWith("Response", StringComparison.Ordinal) &&
        RightmostTypeIdentifier(directive.NamespaceOrType) is { } target &&
        MayBeResponseModel(target);

    internal static string? RightmostTypeIdentifier(TypeSyntax type) => type switch
    {
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        _ => null
    };

    internal string NamespaceName(INamespaceSymbol ns)
    {
        if (_namespaceNames.TryGetValue(ns, out var cached)) return cached;
        var name = ns.ToDisplayString();
        _namespaceNames.Add(ns, name);
        return name;
    }

    internal bool HasInvalidPath(SyntaxTree tree) => _invalidPaths.Count > 0 && _invalidPaths.Contains(ConventionProject.NormalizeSeparators(tree.FilePath));

    internal bool IsEntity(INamedTypeSymbol type) => Symbols.IsEntity(type, Cancellation);

    internal bool IsRepositoryPort(INamedTypeSymbol type) =>
        type.TypeKind == TypeKind.Interface && type.Name.EndsWith("Repository", StringComparison.Ordinal) &&
        Role(type).Role is ConventionArchitecture.Domain or ConventionArchitecture.SharedKernel;

    internal bool HasSubdomainBoundary(INamedTypeSymbol type)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (_subdomainBoundaries.TryGetValue(type, out var cached)) return cached;
        var result = ResolveSubdomainBoundary(type);
        Cancellation.ThrowIfCancellationRequested();
        _subdomainBoundaries.Add(type, result);
        return result;
    }

    private bool ResolveSubdomainBoundary(INamedTypeSymbol type)
    {
        if (Symbols.IsKnown(type, Symbols.PageModel, Cancellation)) return false;
        var role = Role(type).Role;
        if (role == "Domain" || IsEntity(type) || Symbols.IsContext(type, Cancellation) ||
            Symbols.IsKnown(type, Symbols.Configuration, Cancellation) ||
            Symbols.IsKnown(type, Symbols.RepositoryContract, Cancellation) ||
            Symbols.IsKnown(type, Symbols.ServiceContract, Cancellation) ||
            Symbols.IsKnown(type, Symbols.SourceKnownReadOnlyController, Cancellation)) return true;
        if (role is "Application" or "Infra" &&
            (ConventionOwnershipAnalysis.HasEntityBinding(this, type) ||
             ConventionRegistrationAnalysis.IsServiceImplementation(this, type) &&
             Symbols.EffectiveAttributes(type, Symbols.LifetimeAttribute, Cancellation).Any())) return true;
        return type.ContainingType is { } containing && HasSubdomainBoundary(containing);
    }

    internal ConventionInput? PathInput(SyntaxTree tree) =>
        _paths.GetValueOrDefault(ConventionProject.NormalizeSeparators(tree.FilePath));

    internal string? LogicalPath(SyntaxTree tree) => PathInput(tree)?.Get(ConventionInputSyntax.LogicalPathField);

    internal bool HasLogicalPath(string logicalPath)
    {
        if (_logicalPaths is null)
        {
            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var input in _paths.Values)
            {
                Cancellation.ThrowIfCancellationRequested();
                paths.Add(ConventionProject.NormalizeSeparators(input.Get(ConventionInputSyntax.LogicalPathField)));
            }
            _logicalPaths = paths;
        }
        return _logicalPaths.Contains(ConventionProject.NormalizeSeparators(logicalPath));
    }

    internal string? LogicalDirectory(SyntaxTree tree)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (_directories.TryGetValue(tree, out var cached)) return cached;
        string? result = null;
        if (LogicalPath(tree) is { } path)
        {
            path = ConventionProject.NormalizeSeparators(path);
            var separator = path.LastIndexOf('/');
            result = separator < 0 ? "" : path[..separator];
        }
        Cancellation.ThrowIfCancellationRequested();
        _directories.Add(tree, result);
        return result;
    }

    internal bool IsGenerated(SyntaxTree tree)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (_generatedTrees.TryGetValue(tree, out var cached)) return cached;
        var result = GeneratedSource.IsGenerated(tree, Compilation.Options, Options, Cancellation);
        Cancellation.ThrowIfCancellationRequested();
        _generatedTrees.Add(tree, result);
        return result;
    }

    internal SemanticModel SemanticModel(SyntaxTree tree)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (_semanticModels.TryGetValue(tree, out var cached)) return cached;
        var model = Compilation.GetSemanticModel(tree);
        Cancellation.ThrowIfCancellationRequested();
        _semanticModels.Add(tree, model);
        return model;
    }

    internal Location Location(ISymbol symbol)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (_locations.TryGetValue(symbol, out var cached)) return cached;
        var result = Microsoft.CodeAnalysis.Location.None;
        string? selectedPath = null;
        foreach (var location in symbol.Locations)
        {
            Cancellation.ThrowIfCancellationRequested();
            if (!location.IsInSource || location.SourceTree is not { } tree ||
                !Compilation.ContainsSyntaxTree(tree) || IsGenerated(tree)) continue;
            var path = LogicalPath(tree) ?? tree.FilePath;
            var order = StringComparer.Ordinal.Compare(path, selectedPath);
            if (result != Microsoft.CodeAnalysis.Location.None &&
                (order > 0 || order == 0 && location.SourceSpan.Start >= result.SourceSpan.Start)) continue;
            result = location;
            selectedPath = path;
        }
        Cancellation.ThrowIfCancellationRequested();
        _locations.Add(symbol, result);
        return result;
    }

    internal (string Role, string Namespace) Role(INamedTypeSymbol type)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (type.TypeKind == TypeKind.Error || type.ContainingAssembly is not { } assembly) return ("", "");
        if (_assemblyRoles.TryGetValue(assembly, out var role)) return role;
        var project = IsLocal(type) ? Project : ReferenceProject(assembly);
        role = project is not null && ConventionProject.IsRole(project.Role) && ConventionProject.IsNamespace(project.RootNamespace)
            ? (project.Role, project.RootNamespace) : ("", "");
        _assemblyRoles.Add(assembly, role);
        return role;
    }

    internal ConventionOwner? Owner(INamedTypeSymbol type)
    {
        type = type.OriginalDefinition;
        if (_owners.TryGetValue(type, out var cached)) return cached;
        var result = ResolveOwner(type);
        _owners.Add(type, result);
        return result;
    }

    private ConventionOwner? ResolveOwner(INamedTypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Error || type.ContainingAssembly is null) return null;
        if (type.ContainingType is { } containing) return Owner(containing);
        var local = IsLocal(type);
        var project = local ? Project : ReferenceProject(type.ContainingAssembly);
        var role = Role(type);
        if (project is null || role.Role.Length == 0) return null;
        var placement = local ? InferFolderOwner(type, role.Role, project) : null;
        placement ??= InferNamespaceOwner(type, role.Role, role.Namespace, project);
        if (placement is not { } inferred) return null;
        return new(type.ContainingAssembly.Name, inferred.Domain, inferred.Subdomain, role.Role, role.Namespace,
            inferred.HasFolderDomain, project.Module);
    }

    internal string? FeatureOwnerPrefix(ConventionOwner? local, INamedTypeSymbol entity)
    {
        if (Role(entity).Role != ConventionArchitecture.Domain || Owner(entity) is not { } source) return local?.NamespacePrefix;
        if (local is null)
            return Project.DomainLayout.Length == 0
                ? null
                : ConventionNames.OwnerNamespacePrefix(source.Domain, source.Subdomain, Project.DomainLayout == ConventionProject.FoldersLayout);
        if (local.MatchesAcrossLayers(source)) return local.NamespacePrefix;
        var projected = local with { Domain = local.HasFolderDomain ? source.Domain : local.Domain, Subdomain = source.Subdomain };
        return projected.MatchesAcrossLayers(source) ? projected.NamespacePrefix : local.NamespacePrefix;
    }

    internal bool UsesOwnSubdomain(INamedTypeSymbol consumer, INamedTypeSymbol entity)
    {
        if (Owner(consumer) is not { } owner || Owner(entity) is not { } entityOwner) return false;
        if (SymbolEqualityComparer.Default.Equals(consumer.ContainingAssembly, entity.ContainingAssembly))
            return owner.SameOwner(entityOwner);
        if (!owner.MatchesAcrossLayers(entityOwner)) return false;
        // A referencing layer can implement a Domain subdomain without sharing its project name.
        // Separate Domain assemblies retain distinct ownership even when subdomain names coincide.
        if (owner.Role is not ("Infra" or "Application" or "Hosted") || entityOwner.Role != "Domain") return false;
        return ReachableAssemblies(consumer.ContainingAssembly).Contains(entity.ContainingAssembly);
    }

    private HashSet<IAssemblySymbol> ReachableAssemblies(IAssemblySymbol root)
    {
        if (_reachableAssemblies.TryGetValue(root, out var reachable)) return reachable;
        reachable = [with(SymbolEqualityComparer.Default)];
        var pending = new Stack<IAssemblySymbol>();
        pending.Push(root);
        while (pending.TryPop(out var assembly))
        {
            Cancellation.ThrowIfCancellationRequested();
            if (!reachable.Add(assembly)) continue;
            foreach (var module in assembly.Modules)
            {
                foreach (var reference in module.ReferencedAssemblySymbols)
                    pending.Push(reference);
            }
        }
        _reachableAssemblies.Add(root, reachable);
        return reachable;
    }

    internal static int OwnerSegmentOffset(string role, string[] parts) =>
        parts.Length > 0 &&
        (ConventionArchitecture.SubdomainContainer(role) is { Length: > 0 } container && parts[0] == container ||
         role == ConventionArchitecture.Hosted && parts[0] == "Pages")
            ? 1
            : 0;

    internal string? AgreedLogicalDirectory(INamedTypeSymbol type, (string Role, string Namespace) role, ConventionOwner owner)
    {
        if (!IsLocal(type)) return null;
        string? agreed = null;
        var references = type.DeclaringSyntaxReferences;
        for (var index = 0; index < references.Length; index++)
        {
            Cancellation.ThrowIfCancellationRequested();
            var tree = references[index].SyntaxTree;
            if (IsGenerated(tree)) continue;
            if (LogicalDirectory(tree) is not { } directory) return null;
            if (directory.Length == 0) return null;
            if (agreed is not null && agreed != directory) return null;
            agreed = directory;
        }
        if (agreed is null) return null;
        var parts = agreed.Split('/');
        if (!parts.All(SyntaxFacts.IsValidIdentifier)) return null;
        return MatchesOwner(InferPlacement(type, role.Role, parts, Project), owner) ? agreed : null;
    }

    internal bool NamespaceMatchesOwner(INamedTypeSymbol type, (string Role, string Namespace) role, ConventionOwner owner) =>
        MatchesOwner(InferNamespaceOwner(type, role.Role, role.Namespace, Project), owner);

    private static bool MatchesOwner((string Domain, string Subdomain, bool HasFolderDomain)? inferred, ConventionOwner owner) =>
        inferred is { } placement &&
        placement.Domain == owner.Domain && placement.Subdomain == owner.Subdomain &&
        placement.HasFolderDomain == owner.HasFolderDomain;

    private (string Domain, string Subdomain, bool HasFolderDomain)? InferFolderOwner(
        INamedTypeSymbol type, string role, ConventionProject project)
    {
        (string Domain, string Subdomain, bool HasFolderDomain)? owner = null;
        var references = type.DeclaringSyntaxReferences;
        for (var index = 0; index < references.Length; index++)
        {
            Cancellation.ThrowIfCancellationRequested();
            var tree = references[index].SyntaxTree;
            if (IsGenerated(tree)) continue;
            if (LogicalDirectory(tree) is not { } directory) return null;
            if (directory.Length == 0) return null;
            var placement = InferPlacement(type, role, directory.Split('/'), project);
            // Conflicting partial homes are checked individually against their common namespace.
            if (placement is not { } candidate || !SyntaxFacts.IsValidIdentifier(candidate.Subdomain) ||
                candidate.HasFolderDomain && !SyntaxFacts.IsValidIdentifier(candidate.Domain) ||
                owner.HasValue && owner.Value != candidate) return null;
            owner = placement;
        }
        return owner;
    }

    private (string Domain, string Subdomain, bool HasFolderDomain)? InferNamespaceOwner(
        INamedTypeSymbol type, string role, string rootNamespace, ConventionProject project)
    {
        var ns = NamespaceName(type.ContainingNamespace);
        if (rootNamespace.Length == 0 || !ns.StartsWith(rootNamespace + ".", StringComparison.Ordinal)) return null;
        return InferPlacement(type, role, ns[(rootNamespace.Length + 1)..].Split('.'), project);
    }

    private (string Domain, string Subdomain, bool HasFolderDomain)? InferPlacement(
        INamedTypeSymbol type, string role, string[] parts, ConventionProject project)
    {
        if (project.DomainLayout.Length == 0) return null;
        var index = OwnerSegmentOffset(role, parts);
        var isFoldersLayout = project.DomainLayout == ConventionProject.FoldersLayout;
        if (ConventionNames.InferNamespaceOwner(parts, index, isFoldersLayout, project.DefaultDomain) is not { } inferred)
            return null;
        if (role == ConventionArchitecture.Domain &&
            ConventionNames.IsMissingEntitySubdomain(parts, index, isFoldersLayout, type.Name) &&
            Symbols.IsKnown(type, Symbols.Entity, Cancellation))
            return null;
        return inferred;
    }

    internal ConventionProject? ReferenceProject(IAssemblySymbol? assembly)
    {
        if (assembly is null) return null;
        if (_referenceProjects.TryGetValue(assembly, out var existing)) return existing;
        var metadata = AssemblyMetadata(assembly);
        var parsed = ConventionNames.ParseReferenceMetadata(assembly.Name, metadata);
        if (!parsed.Valid)
        {
            Diagnostics.Add(ConventionProject.InputIssue(assembly.Name + ":" + parsed.ErrorProperty,
                parsed.ErrorProblem, parsed.ErrorRemedy));
            _referenceProjects.Add(assembly, null);
            return null;
        }
        ConventionProject? project = ConventionProject.Create(assembly.Name, parsed.ProjectName, parsed.RootNamespace, parsed.DomainLayout);
        if (project.Diagnostics.IsEmpty && !project.Enabled) project = null;
        else if (!project.Diagnostics.IsEmpty)
        {
            // An ordinary package name can contain a layer token without declaring a DRN project.
            if (parsed.HasExplicitProjectName || parsed.HasExplicitRootNamespace || parsed.HasExplicitDomainLayout)
                Diagnostics.Add(ConventionProject.InputIssue(assembly.Name, "incomplete", "reference-visible project identity"));
            project = null;
        }
        _referenceProjects.Add(assembly, project);
        return project;
    }

    internal ImmutableArray<KeyValuePair<string, string>> AssemblyMetadata(IAssemblySymbol assembly)
    {
        Cancellation.ThrowIfCancellationRequested();
        if (_assemblyMetadata.TryGetValue(assembly, out var cached)) return cached;
        var metadata = ImmutableArray.CreateBuilder<KeyValuePair<string, string>>();
        foreach (var attribute in assembly.GetAttributes())
        {
            Cancellation.ThrowIfCancellationRequested();
            if (ConventionSymbols.Same(attribute.AttributeClass, Symbols.AssemblyMetadataAttribute) &&
                ConventionNames.TryReadAssemblyMetadata(attribute, out var entry)) metadata.Add(entry);
        }
        var result = metadata.ToImmutable();
        Cancellation.ThrowIfCancellationRequested();
        _assemblyMetadata.Add(assembly, result);
        return result;
    }

    private Dictionary<string, PortableExecutableReference> BuildPortableExecutableReferences()
    {
        Cancellation.ThrowIfCancellationRequested();
        var metadata = new Dictionary<string, PortableExecutableReference>(StringComparer.Ordinal);
        foreach (var reference in Compilation.References)
        {
            Cancellation.ThrowIfCancellationRequested();
            if (reference is PortableExecutableReference { FilePath: { } filePath } pe)
                metadata.TryAdd(ConventionProject.NormalizeSeparators(filePath), pe);
        }
        return metadata;
    }

    internal Location AttributeLocation(AttributeData attribute, INamedTypeSymbol fallback) =>
        attribute.ApplicationSyntaxReference is { } reference && Compilation.ContainsSyntaxTree(reference.SyntaxTree)
            ? reference.GetSyntax(Cancellation).GetLocation() : Location(fallback);

    private sealed class SymbolPairComparer : IEqualityComparer<(INamedTypeSymbol Owner, IMethodSymbol Method)>
    {
        internal static SymbolPairComparer Instance { get; } = new();

        public bool Equals((INamedTypeSymbol Owner, IMethodSymbol Method) x, (INamedTypeSymbol Owner, IMethodSymbol Method) y) =>
            SymbolEqualityComparer.Default.Equals(x.Owner, y.Owner) &&
            SymbolEqualityComparer.Default.Equals(x.Method, y.Method);

        public int GetHashCode((INamedTypeSymbol Owner, IMethodSymbol Method) obj) =>
            HashCode.Combine(
                SymbolEqualityComparer.Default.GetHashCode(obj.Owner),
                SymbolEqualityComparer.Default.GetHashCode(obj.Method));
    }
}
