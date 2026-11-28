namespace DRN.Framework.SharedKernel.Analyzers.Conventions;

internal static class ConventionInfrastructureAnalysis
{
    internal static void Analyze(ConventionFacts facts)
    {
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
            AnalyzeInfraType(facts, type, location);
            if (type.TypeKind == TypeKind.Class) AnalyzeMigrationAttributes(facts, type, location);
        }
    }

    private static void AnalyzeInfraType(ConventionFacts facts, INamedTypeSymbol type, Location location)
    {
        if (location == Location.None) return;
        if (facts.Role(type).Role == ConventionArchitecture.Infra) CheckPersistenceTypes(facts, type, location);
        if (type.TypeKind == TypeKind.Class && IsDrnContext(facts, type))
        {
            CheckDatabaseFolder(facts, type, type, location);
            if (facts.Symbols.IsKnown(type, facts.Symbols.DrnContext, facts.Cancellation) ||
                facts.Symbols.IsKnown(type, facts.Symbols.DrnIdentityContext, facts.Cancellation))
                CheckOptions(facts, type, location);
        }
    }

    private static void CheckPersistenceTypes(ConventionFacts facts, INamedTypeSymbol type, Location location)
    {
        var configurations = facts.Symbols.Bindings(type, facts.Symbols.Configuration, facts.Cancellation);
        if (!configurations.IsEmpty)
            CheckBoundFolder(facts, type, location, ConventionNames.Configurations, configurations.Select(binding => binding.TypeArguments[0]));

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
                    CheckBoundFolder(facts, type, location, ConventionNames.Repositories, repositories.Select(binding => binding.TypeArguments[0]), context);
            }
            else
            {
                CheckBoundFolder(facts, type, location, ConventionNames.Repositories, repositories.Select(binding => binding.TypeArguments[0]));
            }
        }
        else if (type.AllInterfaces.Any(facts.IsRepositoryPort))
            CheckBoundFolder(facts, type, location, ConventionNames.Repositories, type.AllInterfaces.Where(facts.IsRepositoryPort));
    }

    private static void CheckBoundFolder(ConventionFacts facts, INamedTypeSymbol type, Location location,
        string folder, IEnumerable<ITypeSymbol> bindings, INamedTypeSymbol? ownerType = null)
    {
        ownerType ??= type;
        var owner = facts.Owner(ownerType);
        if (facts.HasInvalidOwner(type) || facts.HasInvalidOwner(ownerType)) return;
        var owners = new HashSet<string>(StringComparer.Ordinal);
        foreach (var binding in bindings)
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            var prefix = binding is INamedTypeSymbol { TypeKind: not TypeKind.Error } source
                ? facts.FeatureOwnerPrefix(owner, source) : owner?.NamespacePrefix;
            if (owners.Add(prefix ?? "")) CheckDatabaseFolder(facts, type, ownerType, location, folder, ownerPrefix: prefix);
        }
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
        var conflict = type.ContainingNamespace.ToDisplayString() != expectedNamespace;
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
            conflict = true;
            (evidence ??= []).Add(reference.GetSyntax(facts.Cancellation).GetLocation());
        }
        // Ownership analysis already reports missing paths for ordinary contexts, repositories and configurations.
        if (missing && (includeGenerated || facts.Symbols.IsKnown(type, facts.Symbols.ContextOptionsAttribute, facts.Cancellation) ||
                        child == ConventionNames.Repositories && !facts.Symbols.IsKnown(type, facts.Symbols.RepositoryContract, facts.Cancellation)))
            facts.Diagnostics.Add(ConventionProject.InputIssue(ConventionSymbols.MetadataName(type),
                "missing logical source placement", "Compile or Link path", location));
        if (conflict)
            facts.Diagnostics.Add(Diagnostic.Create(ConventionDiagnosticDescriptors.InfrastructureFolder, location,
                additionalLocations: evidence, properties: Properties(type), messageArgs: [type.Name, directoryName, expectedNamespace]));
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
            if (facts.IsLocal(options) && IsDirectContextAttribute(facts, context, attribute))
            {
                var optionsLocation = facts.Location(options);
                if (optionsLocation != Location.None) CheckDatabaseFolder(facts, options, context, optionsLocation);
            }
            if (IsValidOptionsName(options.Name, context.Name)) continue;
            var attributeLocation = IsDirectContextAttribute(facts, context, attribute)
                ? attribute.ApplicationSyntaxReference!.GetSyntax(facts.Cancellation).GetLocation()
                : location;
            facts.Diagnostics.Add(Diagnostic.Create(ConventionDiagnosticDescriptors.ContextOptionsName, attributeLocation,
                Properties(context), options.Name, context.Name));
        }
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
}
