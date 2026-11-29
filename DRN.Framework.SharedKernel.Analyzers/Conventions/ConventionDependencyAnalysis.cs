namespace DRN.Framework.SharedKernel.Analyzers.Conventions;

internal static class ConventionDependencyAnalysis
{
    internal static void Analyze(ConventionFacts facts)
    {
        if (facts.Diagnostics.Any(diagnostic => diagnostic.Descriptor == ConventionDiagnosticDescriptors.InvalidInput)) return;
        var references = facts.Records.Where(record => record.Kind == ConventionInputSyntax.ReferenceKind).ToArray();
        var inventories = references.Where(record =>
            record.Identity == ConventionInputSyntax.InventoryIdentity &&
            record.Get(ConventionInputSyntax.StageField) == ConventionInputSyntax.CompleteStage).ToArray();
        if (inventories is not [var inventory]) return;
        var direct = ReadDirectProjects(facts, references, out var metadata);
        // An unresolved declared edge is incomplete evidence, not proof that a layer is absent.
        if (direct is null || facts.Diagnostics.Any(diagnostic => diagnostic.Descriptor == ConventionDiagnosticDescriptors.InvalidInput)) return;
        var roles = facts.Records.Where(record => record.Kind == ConventionInputSyntax.RoleKind).Select(record => record.Identity)
            .Append(facts.Project.Role).Distinct(StringComparer.Ordinal);
        foreach (var role in roles)
        {
            foreach (var dependency in ConventionArchitecture.Required(role))
            {
                var matches = direct.Where(item => item.Project.Role == dependency).ToArray();
                if (matches.Length == 0) CheckMissingLayer(facts, role, dependency, references, metadata, inventory.Location);
                else if (role == ConventionArchitecture.Infra) AnalyzeSubdomains(facts, matches, inventory.Location);
            }
        }
    }

    private static void CheckMissingLayer(ConventionFacts facts, string role, string dependency, ConventionInput[] references,
        Dictionary<string, PortableExecutableReference> metadata, Location location)
    {
        if (role == ConventionArchitecture.Domain && dependency == ConventionArchitecture.Contract)
        {
            ValidateResolvedProjectMetadata(facts, references, metadata);
            if (facts.Diagnostics.Any(diagnostic => diagnostic.Descriptor == ConventionDiagnosticDescriptors.InvalidInput)) return;
        }
        facts.Diagnostics.Add(Diagnostic.Create(ConventionDiagnosticDescriptors.RequiredReference, location,
            ImmutableDictionary<string, string?>.Empty.Add("Target", facts.Project.AssemblyName + ":" + dependency),
            facts.Project.Name, $"a direct project reference to its '{dependency}' layer"));
    }

    private static void ValidateResolvedProjectMetadata(ConventionFacts facts, ConventionInput[] references,
        Dictionary<string, PortableExecutableReference> metadata)
    {
        foreach (var record in references)
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            if (record.Get(ConventionInputSyntax.StageField) != "Resolved") continue;
            if (record.Get(ConventionInputSyntax.PackageField).Length == 0 && record.Get(ConventionInputSyntax.ProjectField).Length == 0 &&
                record.Get(ConventionInputSyntax.OriginalProjectField).Length == 0) continue;
            if (!metadata.TryGetValue(ConventionProject.NormalizeSeparators(record.Identity), out var reference) ||
                facts.Compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol assembly) continue;
            // Reading each producer's metadata also reports invalid convention inputs.
            facts.ReferenceProject(assembly);
        }
    }

    internal static List<(IAssemblySymbol Assembly, ConventionProject Project)>? ReadDirectProjects(
        ConventionFacts facts, ConventionInput[] references, out Dictionary<string, PortableExecutableReference> metadata)
    {
        var result = new List<(IAssemblySymbol, ConventionProject)>();
        metadata = new Dictionary<string, PortableExecutableReference>(StringComparer.Ordinal);
        foreach (var reference in facts.Compilation.References)
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            if (reference is PortableExecutableReference { FilePath: { } filePath } pe)
                metadata.TryAdd(ConventionProject.NormalizeSeparators(filePath), pe);
        }
        var (byProject, byOriginalProject) = IndexResolvedReferences(facts, references);
        var matched = new List<(int Index, ConventionInput Record)>();
        foreach (var declared in references.Where(record =>
                     record.Get(ConventionInputSyntax.StageField) == ConventionInputSyntax.ProjectField))
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            if (!TryAppendMatchedAssemblies(facts, declared, byProject, byOriginalProject, metadata, matched, result))
                return null;
        }
        return result;
    }

    private static (Dictionary<string, List<(int Index, ConventionInput Record)>> ByProject,
        Dictionary<string, List<(int Index, ConventionInput Record)>> ByOriginalProject) IndexResolvedReferences(
        ConventionFacts facts, ConventionInput[] references)
    {
        var byProject = new Dictionary<string, List<(int Index, ConventionInput Record)>>(StringComparer.Ordinal);
        var byOriginalProject = new Dictionary<string, List<(int Index, ConventionInput Record)>>(StringComparer.Ordinal);
        for (var index = 0; index < references.Length; index++)
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            var record = references[index];
            if (record.Get(ConventionInputSyntax.StageField) != "Resolved") continue;
            var projectPath = ConventionProject.NormalizeSeparators(record.Get(ConventionInputSyntax.ProjectField));
            if (!byProject.TryGetValue(projectPath, out var projectList))
            {
                projectList = [];
                byProject.Add(projectPath, projectList);
            }
            projectList.Add((index, record));
            var originalPath = ConventionProject.NormalizeSeparators(record.Get(ConventionInputSyntax.OriginalProjectField));
            if (!byOriginalProject.TryGetValue(originalPath, out var originalList))
            {
                originalList = [];
                byOriginalProject.Add(originalPath, originalList);
            }
            originalList.Add((index, record));
        }
        return (byProject, byOriginalProject);
    }

    private static bool TryAppendMatchedAssemblies(ConventionFacts facts, ConventionInput declared,
        Dictionary<string, List<(int Index, ConventionInput Record)>> byProject,
        Dictionary<string, List<(int Index, ConventionInput Record)>> byOriginalProject,
        Dictionary<string, PortableExecutableReference> metadata,
        List<(int Index, ConventionInput Record)> matched,
        List<(IAssemblySymbol Assembly, ConventionProject Project)> result)
    {
        matched.Clear();
        if (byProject.TryGetValue(ConventionProject.NormalizeSeparators(declared.Identity), out var projectMatches))
            matched.AddRange(projectMatches);
        var source = declared.Get(ConventionInputSyntax.SourceField);
        if (source.Length > 0 && byOriginalProject.TryGetValue(ConventionProject.NormalizeSeparators(source), out var originalMatches))
            matched.AddRange(originalMatches);
        if (matched.Count == 0) return false;
        matched.Sort(static (left, right) => left.Index.CompareTo(right.Index));
        var previousIndex = -1;
        foreach (var (index, record) in matched)
        {
            if (index == previousIndex) continue;
            previousIndex = index;
            if (!metadata.TryGetValue(ConventionProject.NormalizeSeparators(record.Identity), out var reference) ||
                facts.Compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol assembly) return false;
            if (facts.ReferenceProject(assembly) is { } project) result.Add((assembly, project));
        }
        return true;
    }

    private static void AnalyzeSubdomains(ConventionFacts facts,
        (IAssemblySymbol Assembly, ConventionProject Project)[] domains, Location inventoryLocation)
    {
        var subdomains = CollectPopulatedSubdomains(facts, domains);
        if (subdomains.Count == 0)
        {
            facts.Diagnostics.Add(Diagnostic.Create(ConventionDiagnosticDescriptors.DomainSubdomain, inventoryLocation,
                ImmutableDictionary<string, string?>.Empty.Add(ConventionInputSyntax.TargetField,
                    facts.Project.AssemblyName + ":" + ConventionArchitecture.Domain),
                facts.Project.Name, "<any>"));
            return;
        }
        foreach (var type in facts.Types)
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            if (!IsMissingDomainSubdomain(facts, type, subdomains, out var owner)) continue;
            var location = facts.Location(type);
            if (location == Location.None) continue;
            facts.Diagnostics.Add(Diagnostic.Create(ConventionDiagnosticDescriptors.DomainSubdomain, location,
                ImmutableDictionary<string, string?>.Empty.Add(ConventionInputSyntax.TargetField, type.GetDocumentationCommentId()),
                type.Name, owner ?? "<unowned>"));
        }
    }

    private static HashSet<ConventionOwner> CollectPopulatedSubdomains(ConventionFacts facts,
        (IAssemblySymbol Assembly, ConventionProject Project)[] domains)
    {
        var subdomains = new HashSet<ConventionOwner>();
        foreach (var (assembly, _) in domains)
            CollectAssemblySubdomains(facts, assembly, subdomains);
        return subdomains;
    }

    private static void CollectAssemblySubdomains(ConventionFacts facts, IAssemblySymbol assembly,
        HashSet<ConventionOwner> subdomains)
    {
        var pending = new Stack<INamespaceOrTypeSymbol>();
        pending.Push(assembly.GlobalNamespace);
        while (pending.TryPop(out var container))
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            CollectContainerSubdomains(facts, container, pending, subdomains);
        }
    }

    private static void CollectContainerSubdomains(ConventionFacts facts, INamespaceOrTypeSymbol container,
        Stack<INamespaceOrTypeSymbol> pending, HashSet<ConventionOwner> subdomains)
    {
        foreach (var member in container.GetMembers())
        {
            if (member is INamespaceSymbol ns)
            {
                pending.Push(ns);
                continue;
            }
            if (member is not INamedTypeSymbol type) continue;
            pending.Push(type);
            if (!type.IsImplicitlyDeclared && type.CanBeReferencedByName &&
                facts.Owner(type) is { Role: ConventionArchitecture.Domain } owner)
                subdomains.Add(owner);
        }
    }

    private static bool IsMissingDomainSubdomain(ConventionFacts facts, INamedTypeSymbol type,
        HashSet<ConventionOwner> subdomains, out string? owner)
    {
        owner = null;
        if (type.TypeKind != TypeKind.Class || type.IsAbstract || facts.Symbols.IsOpen(type, facts.Cancellation) ||
            facts.Role(type).Role != ConventionArchitecture.Infra || facts.HasInvalidOwner(type)) return false;
        if (!facts.Symbols.IsContext(type, facts.Cancellation) &&
            !facts.Symbols.IsKnown(type, facts.Symbols.RepositoryContract, facts.Cancellation)) return false;
        var resolved = facts.Owner(type);
        owner = resolved?.DisplayName;
        return resolved is null || !subdomains.Any(entry => entry.MatchesAcrossLayers(resolved));
    }
}
