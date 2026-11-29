namespace DRN.Framework.SharedKernel.Analyzers.Conventions;

internal static class ConventionInfrastructureAnalysis
{
    internal static void Analyze(ConventionFacts facts)
    {
        ConfigurationContexts? configurationContexts = null;
        foreach (var type in facts.Types)
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct)) continue;
            var location = facts.Location(type);
            if (type.IsAbstract || facts.Symbols.IsOpen(type, facts.Cancellation))
            {
                if (location != Location.None && IsDrnContext(facts, type))
                    CheckDatabaseFolder(facts, type, type, location);
                continue;
            }
            AnalyzeInfraType(facts, type, location, ref configurationContexts);
            if (type.TypeKind == TypeKind.Class) AnalyzeMigrationAttributes(facts, type, location);
        }
    }

    private static void AnalyzeInfraType(ConventionFacts facts, INamedTypeSymbol type, Location location,
        ref ConfigurationContexts? configurationContexts)
    {
        if (location == Location.None) return;
        if (facts.Role(type).Role == ConventionArchitecture.Infra) CheckPersistenceTypes(facts, type, location, ref configurationContexts);
        if (type.TypeKind == TypeKind.Class && IsDrnContext(facts, type))
        {
            CheckDatabaseFolder(facts, type, type, location);
            if (facts.Symbols.IsKnown(type, facts.Symbols.DrnContext, facts.Cancellation) ||
                facts.Symbols.IsKnown(type, facts.Symbols.DrnIdentityContext, facts.Cancellation))
                CheckOptions(facts, type, location);
        }
    }

    private static void CheckPersistenceTypes(ConventionFacts facts, INamedTypeSymbol type, Location location,
        ref ConfigurationContexts? configurationContexts)
    {
        var configurations = facts.Symbols.Bindings(type, facts.Symbols.Configuration, facts.Cancellation);
        if (!configurations.IsEmpty)
            CheckConfigurationFolder(facts, type, location, configurations, ref configurationContexts);

        var repositories = facts.Symbols.Bindings(type, facts.Symbols.RepositoryContract, facts.Cancellation);
        if (!repositories.IsEmpty)
        {
            if (facts.Symbols.Bindings(type, facts.Symbols.Repository, facts.Cancellation) is [var repository] &&
                repository.TypeArguments[0] is INamedTypeSymbol context && facts.IsLocal(context))
            {
                if (facts.HasInvalidOwner(type) || facts.HasInvalidOwner(context)) return;
                if (facts.Owner(context) is not null)
                    CheckDatabaseFolder(facts, type, context, location, ConventionNames.Repositories);
                else
                    CheckBoundFolder(facts, type, location, ConventionNames.Repositories, repositories, context);
            }
            else
            {
                CheckBoundFolder(facts, type, location, ConventionNames.Repositories, repositories);
            }
        }
        else
        {
            CheckRepositoryPortFolders(facts, type, location);
        }
    }

    private static void CheckConfigurationFolder(ConventionFacts facts, INamedTypeSymbol type, Location location,
        ImmutableArray<INamedTypeSymbol> configurations, ref ConfigurationContexts? configurationContexts)
    {
        if (facts.HasInvalidOwner(type)) return;
        configurationContexts ??= ConfigurationContexts.Create(facts);
        if (configurationContexts.TryResolveOwningContext(type, out var context, out var skip))
        {
            if (!skip && context is not null)
                CheckDatabaseFolder(facts, type, context, location, ConventionNames.Configurations);
            return;
        }
        CheckBoundFolder(facts, type, location, ConventionNames.Configurations, configurations);
    }

    private static void CheckBoundFolder(ConventionFacts facts, INamedTypeSymbol type, Location location,
        string folder, ImmutableArray<INamedTypeSymbol> bindings, INamedTypeSymbol? ownerType = null)
    {
        ownerType ??= type;
        var owner = facts.Owner(ownerType);
        if (facts.HasInvalidOwner(type) || facts.HasInvalidOwner(ownerType)) return;
        string? firstOwner = null;
        HashSet<string>? owners = null;
        foreach (var binding in bindings)
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            var prefix = binding.TypeArguments[0] is INamedTypeSymbol { TypeKind: not TypeKind.Error } source
                ? facts.FeatureOwnerPrefix(owner, source) : owner?.NamespacePrefix;
            if (AddOwnerPrefix(ref firstOwner, ref owners, prefix ?? ""))
                CheckDatabaseFolder(facts, type, ownerType, location, folder, ownerPrefix: prefix);
        }
    }

    private static void CheckRepositoryPortFolders(ConventionFacts facts, INamedTypeSymbol type, Location location)
    {
        ConventionOwner? owner = null;
        var ownerLoaded = false;
        string? firstOwner = null;
        HashSet<string>? owners = null;
        foreach (var contract in type.AllInterfaces)
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            if (!facts.IsRepositoryPort(contract)) continue;
            if (!ownerLoaded)
            {
                owner = facts.Owner(type);
                if (facts.HasInvalidOwner(type)) return;
                ownerLoaded = true;
            }
            var prefix = facts.FeatureOwnerPrefix(owner, contract);
            if (AddOwnerPrefix(ref firstOwner, ref owners, prefix ?? ""))
                CheckDatabaseFolder(facts, type, type, location, ConventionNames.Repositories, ownerPrefix: prefix);
        }
    }

    private static bool AddOwnerPrefix(ref string? firstOwner, ref HashSet<string>? owners, string prefix)
    {
        if (firstOwner is null)
        {
            firstOwner = prefix;
            return true;
        }
        if (owners is null)
        {
            if (string.Equals(firstOwner, prefix, StringComparison.Ordinal)) return false;
            owners = new(StringComparer.Ordinal) { firstOwner };
        }
        return owners.Add(prefix);
    }

    private static void AnalyzeMigrationAttributes(ConventionFacts facts, INamedTypeSymbol type, Location location)
    {
        if (!facts.Symbols.IsKnown(type, facts.Symbols.Migration, facts.Cancellation) &&
            !facts.Symbols.IsKnown(type, facts.Symbols.Snapshot, facts.Cancellation)) return;
        foreach (var attribute in type.GetAttributes())
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            if (!ConventionSymbols.Same(attribute.AttributeClass, facts.Symbols.ContextAttribute) ||
                attribute.ConstructorArguments is not [{ Value: INamedTypeSymbol context }] || !IsDrnContext(facts, context)) continue;
            var anchor = location != Location.None ? location : facts.Location(context);
            if (anchor == Location.None) anchor = facts.ContextInput(context)?.Location ?? Location.None;
            CheckDatabaseFolder(facts, type, context, anchor, "Migrations", includeGenerated: true);
        }
    }

    private static bool IsDrnContext(ConventionFacts facts, INamedTypeSymbol type) =>
        facts.Symbols.IsKnown(type, facts.Symbols.Context, facts.Cancellation) &&
        facts.Symbols.IsKnown(type, facts.Symbols.DbContext, facts.Cancellation);

    private static void CheckDatabaseFolder(ConventionFacts facts, INamedTypeSymbol type, INamedTypeSymbol ownerType,
        Location location, string? child = null, bool includeGenerated = false, string? ownerPrefix = null)
    {
        var role = facts.Role(type);
        if (role.Role != ConventionArchitecture.Infra) return;
        var owner = facts.Owner(ownerType);
        if (facts.HasInvalidOwner(ownerType) || owner is null && !facts.IsLocal(ownerType)) return;
        var folderDomain = facts.Project.DomainLayout == ConventionProject.FoldersLayout;
        ownerPrefix ??= ConventionNames.OwnerNamespacePrefix(owner?.Domain ?? "<Domain>", owner?.Subdomain ?? "<Subdomain>", folderDomain);
        var area = ConventionNames.Databases + "." + ownerPrefix + (child is null ? "" : "." + child);
        var expectedNamespace = role.Namespace + "." + area;
        var directoryName = (role.PathPrefix.Length > 0 ? role.PathPrefix + "/" : "") + area.Replace('.', '/');
        var (evidence, missing) = InspectDatabaseDirectories(facts, type, directoryName, includeGenerated);
        // Ownership analysis already reports missing paths for ordinary contexts, repositories and configurations.
        if (missing && (includeGenerated || facts.Symbols.IsKnown(type, facts.Symbols.ContextOptionsAttribute, facts.Cancellation) ||
                        child == ConventionNames.Repositories && !facts.Symbols.IsKnown(type, facts.Symbols.RepositoryContract, facts.Cancellation)))
            facts.Diagnostics.Add(ConventionProject.InputIssue(ConventionSymbols.MetadataName(type),
                "missing logical source placement", "Compile or Link path", location));
        if (facts.NamespaceName(type.ContainingNamespace) != expectedNamespace || evidence is not null)
            facts.Diagnostics.Add(Diagnostic.Create(ConventionDiagnosticDescriptors.InfrastructureFolder, location,
                additionalLocations: evidence, properties: Properties(type), messageArgs: [type.Name, directoryName, expectedNamespace]));
    }

    private static (List<Location>? Evidence, bool Missing) InspectDatabaseDirectories(ConventionFacts facts,
        INamedTypeSymbol type, string directoryName, bool includeGenerated)
    {
        var missing = false;
        List<Location>? evidence = null;
        foreach (var reference in type.DeclaringSyntaxReferences)
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            var tree = reference.SyntaxTree;
            if (!includeGenerated && facts.IsGenerated(tree) || facts.HasInvalidPath(tree)) continue;
            var directory = facts.LogicalDirectory(tree);
            if (directory is null) { missing = true; continue; }
            if (directory.Value.Directory == directoryName) continue;
            (evidence ??= []).Add(reference.GetSyntax(facts.Cancellation).GetLocation());
        }
        return (evidence, missing);
    }

    private static void CheckOptions(ConventionFacts facts, INamedTypeSymbol context, Location location)
    {
        if (facts.Symbols.ContextOptionsAttribute is null) return;
        var hasDeclaredOptions = context.GetAttributes().Any(attribute =>
            ConventionSymbols.Is(attribute.AttributeClass, facts.Symbols.ContextOptionsAttribute, facts.Cancellation) &&
            !SymbolEqualityComparer.Default.Equals(attribute.AttributeClass?.ContainingAssembly,
                facts.Symbols.ContextOptionsAttribute.ContainingAssembly));
        if (!hasDeclaredOptions)
            facts.Diagnostics.Add(Diagnostic.Create(ConventionDiagnosticDescriptors.ContextOptionsRequired, location,
                Properties(context), context.Name));
        foreach (var attribute in facts.Symbols.EffectiveAttributes(context, facts.Symbols.ContextOptionsAttribute, facts.Cancellation))
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            if (attribute.AttributeClass is not { } options ||
                SymbolEqualityComparer.Default.Equals(options.ContainingAssembly, facts.Symbols.ContextOptionsAttribute.ContainingAssembly)) continue;
            CheckOptionsAttribute(facts, context, location, attribute, options);
        }
    }

    private static void CheckOptionsAttribute(ConventionFacts facts, INamedTypeSymbol context, Location location,
        AttributeData attribute, INamedTypeSymbol options)
    {
        var direct = IsDirectContextAttribute(facts, context, attribute);
        if (direct && facts.IsLocal(options))
        {
            var optionsLocation = facts.Location(options);
            if (optionsLocation != Location.None) CheckDatabaseFolder(facts, options, context, optionsLocation);
        }
        if (IsValidOptionsName(options.Name, context.Name)) return;
        var attributeLocation = direct ? attribute.ApplicationSyntaxReference!.GetSyntax(facts.Cancellation).GetLocation() : location;
        facts.Diagnostics.Add(Diagnostic.Create(ConventionDiagnosticDescriptors.ContextOptionsName, attributeLocation,
            Properties(context), options.Name, context.Name));
    }

    private static bool IsValidOptionsName(string optionsName, string contextName)
    {
        var name = optionsName.EndsWith("Attribute", StringComparison.Ordinal) ? optionsName[..^"Attribute".Length] : optionsName;
        return name.StartsWith(contextName, StringComparison.Ordinal) && name.EndsWith("Options", StringComparison.Ordinal) &&
               name.Length >= contextName.Length + "Options".Length;
    }

    private static bool IsDirectContextAttribute(ConventionFacts facts, INamedTypeSymbol context, AttributeData attribute) =>
        attribute.ApplicationSyntaxReference is { } reference &&
        facts.Compilation.ContainsSyntaxTree(reference.SyntaxTree) && !facts.IsGenerated(reference.SyntaxTree) &&
        context.GetAttributes().Any(declared => declared.ApplicationSyntaxReference is { } declaredRef &&
            ReferenceEquals(declaredRef.SyntaxTree, reference.SyntaxTree) && declaredRef.Span == reference.Span);

    private static ImmutableDictionary<string, string?> Properties(ISymbol symbol) =>
        ImmutableDictionary<string, string?>.Empty.Add("Target", symbol.GetDocumentationCommentId());

    private sealed class ConfigurationContexts(ConventionFacts facts,
        Dictionary<INamedTypeSymbol, List<INamedTypeSymbol>> explicitMappings,
        HashSet<INamedTypeSymbol> invalidExplicitMappings,
        Dictionary<INamespaceSymbol, List<INamedTypeSymbol>> byNamespace)
    {
        internal static ConfigurationContexts Create(ConventionFacts facts)
        {
            var (explicitMappings, invalidExplicitMappings) = IndexExplicitContexts(facts);
            return new(
                facts,
                explicitMappings,
                invalidExplicitMappings,
                ConventionPersistenceAnalysis.IndexLocalInfraContextsByNamespace(facts,
                    context => facts.HasInvalidOwner(context) || facts.Owner(context) is not null));
        }

        internal bool TryResolveOwningContext(INamedTypeSymbol configuration, out INamedTypeSymbol? context, out bool skip)
        {
            context = null;
            skip = false;
            if (invalidExplicitMappings.Count > 0 && invalidExplicitMappings.Contains(configuration))
            {
                skip = true;
                return true;
            }
            var candidates = explicitMappings.Count > 0 && explicitMappings.TryGetValue(configuration, out var declared)
                ? declared
                : ConventionPersistenceAnalysis.FindNearestAreaContexts(configuration, byNamespace, facts.Cancellation);
            return candidates is not null && TrySelectContext(candidates, out context, out skip);
        }

        private bool TrySelectContext(List<INamedTypeSymbol> candidates, out INamedTypeSymbol? context, out bool skip)
        {
            context = null;
            skip = false;
            var conflict = false;
            ConventionOwner? selectedOwner = null;
            foreach (var candidate in candidates)
            {
                facts.Cancellation.ThrowIfCancellationRequested();
                var owner = facts.Owner(candidate);
                if (facts.HasInvalidOwner(candidate)) { context = null; skip = true; return true; }
                if (conflict || owner is null) continue;
                if (selectedOwner is null)
                {
                    selectedOwner = owner;
                    context = candidate;
                    continue;
                }
                if (!selectedOwner.SameOwner(owner)) { context = null; conflict = true; }
            }
            return !conflict && context is not null;
        }

        private static (Dictionary<INamedTypeSymbol, List<INamedTypeSymbol>> Mappings,
            HashSet<INamedTypeSymbol> Invalid) IndexExplicitContexts(ConventionFacts facts)
        {
            var mappings = new Dictionary<INamedTypeSymbol, List<INamedTypeSymbol>>(SymbolEqualityComparer.Default);
            var invalid = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var input in facts.Records)
            {
                facts.Cancellation.ThrowIfCancellationRequested();
                if (input.Kind != ConventionInputSyntax.ConfigurationKind) continue;
                if (facts.Compilation.GetTypeByMetadataName(input.Identity) is not { } configuration) continue;
                var contextName = input.Get(ConventionInputSyntax.ContextKind);
                var context = facts.Compilation.GetTypeByMetadataName(contextName);
                if (context is null || !facts.Symbols.IsContext(context, facts.Cancellation))
                {
                    invalid.Add(configuration);
                    continue;
                }
                if (!facts.IsLocal(context)) continue;
                ConventionPersistenceAnalysis.AddToMap(mappings, configuration, context);
            }
            return (mappings, invalid);
        }
    }
}
