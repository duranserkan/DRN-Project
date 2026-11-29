namespace DRN.Framework.SharedKernel.Analyzers.Conventions;

internal sealed class ConventionContractMessages(ConventionFacts facts)
{
    private readonly record struct DtoKey(string Root, string Domain, string Subdomain, bool HasFolderDomain, string Stem);
    private readonly record struct Placement(string Namespace, string? Directory);

    private static readonly string[] Actions = ["Create", "Get", "Update", "Delete"];
    private readonly List<INamedTypeSymbol> _messages = [];
    private readonly Dictionary<DtoKey, Placement?> _byStem = [];
    private readonly Dictionary<INamedTypeSymbol, Placement?> _byDto = [with(SymbolEqualityComparer.Default)];

    internal void AddMessage(INamedTypeSymbol message) => _messages.Add(message);

    internal void AddDto(INamedTypeSymbol dto, ConventionOwner? owner, string stem)
    {
        // Keep the owner match while its destination is being migrated so shorter stems cannot take over.
        Placement? placement = ConventionSubdomainAliasAnalysis.HasAliasedDestination(facts, dto)
            ? null : new Placement(facts.NamespaceName(dto.ContainingNamespace), DtoDirectory(dto));
        _byDto.Add(dto, placement);
        if (owner is null) return;

        var key = Key(owner, stem);
        if (!_byStem.TryAdd(key, placement) && _byStem[key] != placement) _byStem[key] = null;
    }

    [SuppressMessage("SonarQube", "S3267", Justification = "Iterating DeclaringSyntaxReferences directly avoids a projection iterator and preserves cancellation before each syntax tree lookup.")]
    private string? DtoDirectory(INamedTypeSymbol dto)
    {
        string? directory = null;
        foreach (var part in dto.DeclaringSyntaxReferences)
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            var tree = part.SyntaxTree;
            if (facts.IsGenerated(tree)) continue;
            if (facts.HasInvalidPath(tree) || facts.LogicalDirectory(tree) is not { } path) return null;
            // Split partial DTOs have a known namespace but no unique folder.
            if (directory is not null && directory != path.Directory) return null;
            directory = path.Directory;
        }
        return directory;
    }

    internal void CheckPlacements()
    {
        var declared = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var input in facts.Records)
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            if (input.Kind == ConventionInputSyntax.ContractMessageKind) CheckMapping(input, declared);
        }

        foreach (var message in _messages)
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            if (declared.Contains(message) || facts.Owner(message) is not { } owner) continue;
            if (FindPlacement(message.Name, owner) is { } placement) CheckPlacement(message, placement);
        }
    }

    private void CheckMapping(ConventionInput input, HashSet<INamedTypeSymbol> declared)
    {
        var message = facts.Compilation.Assembly.GetTypeByMetadataName(input.Identity);
        if (message is null || facts.Role(message).Role != ConventionArchitecture.Contract ||
            ConventionDtoPlacementAnalysis.MessageStemLength(message.Name) == 0 || !facts.Location(message).IsInSource)
        {
            facts.Diagnostics.Add(ConventionProject.InputIssue(input.Identity, "unknown contract message",
                "exact metadata name of a handwritten request or response in this project", input.Location));
            return;
        }

        declared.Add(message);
        var dtoName = input.Get(ConventionInputSyntax.DtoField);
        var shared = input.Get(ConventionInputSyntax.SharedField);
        if (ConventionInputSyntax.IsContractMessageMapping(dtoName, shared))
        {
            if (shared.Length > 0) return;
            var dto = facts.Compilation.Assembly.GetTypeByMetadataName(dtoName);
            if (dto is not null && _byDto.TryGetValue(dto, out var placement))
            {
                if (placement is { } destination) CheckPlacement(message, destination);
                return;
            }
        }
        facts.Diagnostics.Add(ConventionProject.InputIssue(input.Identity, "invalid message ownership",
            "exact metadata name of a public entity DTO in this project or Shared=true", input.Location));
    }

    private Placement? FindPlacement(string name, ConventionOwner owner)
    {
        var length = ConventionDtoPlacementAnalysis.MessageStemLength(name);
        if (TryMatchStem(name, owner, 0, length, out var placement)) return placement;
        foreach (var action in Actions)
        {
            if (length > action.Length && name.StartsWith(action, StringComparison.Ordinal) &&
                IsWordBoundary(name, action.Length))
            {
                TryMatchStem(name, owner, action.Length, length, out placement);
                return placement;
            }
        }
        return null;
    }

    private bool TryMatchStem(string name, ConventionOwner owner, int start, int end, out Placement? placement)
    {
        for (var i = end; i > start; i--)
        {
            if ((i == end || IsWordBoundary(name, i)) && _byStem.TryGetValue(Key(owner, name[start..i]), out placement))
                return true; // A matched owner with no unique, usable destination still stops the search.
        }
        placement = null;
        return false;
    }

    private static bool IsWordBoundary(string name, int index) => char.IsUpper(name[index]) &&
        (!char.IsUpper(name[index - 1]) || char.IsLower(name[index + 1]));

    private DtoKey Key(ConventionOwner owner, string stem) => new(owner.RoleNamespace, owner.Domain,
        facts.SubdomainAliases.TryGetValue(owner.Subdomain, out var canonical) ? canonical : owner.Subdomain,
        owner.HasFolderDomain, stem);

    private void CheckPlacement(INamedTypeSymbol message, Placement placement) =>
        ConventionOwnershipAnalysis.AnalyzeTypePlacement(facts, message, facts.Location(message),
            placement.Namespace, placement.Directory, ConventionDiagnosticDescriptors.DtoMessagePlacement);
}
