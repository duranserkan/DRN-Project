namespace DRN.Framework.SharedKernel.Analyzers.Conventions;

internal static class ConventionNamingAnalysis
{
    internal static void Analyze(ConventionFacts facts)
    {
        foreach (var type in facts.Types)
        {
            facts.Cancellation.ThrowIfCancellationRequested();
            if (type.IsImplicitlyDeclared || facts.Symbols.IsOpen(type, facts.Cancellation) ||
                type.TypeKind != TypeKind.Interface && type.IsAbstract) continue;
            var location = facts.Location(type);
            if (location == Location.None) continue;
            AnalyzeTypeNaming(facts, type, location);
        }
    }

    private static void AnalyzeTypeNaming(ConventionFacts facts, INamedTypeSymbol type, Location location)
    {
        var aggregate = facts.Symbols.IsKnown(type, facts.Symbols.Aggregate, facts.Cancellation);
        var suffix = RequiredSuffix(facts, type, aggregate);
        if (suffix is null)
        {
            if (type.ContainingType is null && facts.Symbols.IsKnown(type, facts.Symbols.Entity, facts.Cancellation))
                CheckEntityPlacement(facts, type, location);
            return;
        }
        var name = type.Name;
        var stemLength = name.Length - suffix.Length;
        var prefixLength = type.TypeKind == TypeKind.Interface && name.StartsWith('I') ? 1 : 0;
        if (stemLength <= prefixLength || !name.EndsWith(suffix, StringComparison.Ordinal))
        {
            facts.Diagnostics.Add(Diagnostic.Create(ConventionDiagnosticDescriptors.RoleSuffix, location,
                Properties(type), name, suffix));
            return;
        }
        if (aggregate && type.ContainingType is null) CheckEntityPlacement(facts, type, location);
    }

    private static void CheckEntityPlacement(ConventionFacts facts, INamedTypeSymbol type, Location location)
    {
        var role = facts.Role(type);
        if (role.Role != ConventionArchitecture.Domain || facts.Owner(type) is not { } owner) return;
        var area = owner.NamespacePrefix + "." + ConventionNames.EntityStem(type.Name);
        var directory = (role.PathPrefix.Length == 0 ? "" : role.PathPrefix + "/") + area.Replace('.', '/');
        ConventionOwnershipAnalysis.AnalyzeTypePlacement(facts, type, location, type.ContainingNamespace.ToDisplayString(),
            role.Namespace + "." + area, directory, ConventionDiagnosticDescriptors.AggregatePlacement, reportMissingPath: false);
    }

    private static string? RequiredSuffix(ConventionFacts facts, INamedTypeSymbol type, bool aggregate)
    {
        if (aggregate) return "Entity";
        if (facts.Symbols.IsKnown(type, facts.Symbols.Configuration, facts.Cancellation)) return "Config";
        if (facts.Symbols.IsKnown(type, facts.Symbols.RepositoryContract, facts.Cancellation)) return "Repository";
        if (facts.Symbols.IsKnown(type, facts.Symbols.Controller, facts.Cancellation)) return "Controller";
        if (facts.Symbols.IsKnown(type, facts.Symbols.ServiceContract, facts.Cancellation)) return "Service";
        if (facts.Role(type).Role != ConventionArchitecture.Application) return null;
        var service = ConventionOwnershipAnalysis.HasEntityBinding(facts, type) ||
            ConventionRegistrationAnalysis.IsServiceImplementation(facts, type) &&
            facts.Symbols.EffectiveAttributes(type, facts.Symbols.LifetimeAttribute, facts.Cancellation).Any();
        return service ? "Service" : null;
    }

    private static ImmutableDictionary<string, string?> Properties(INamedTypeSymbol type) =>
        ImmutableDictionary<string, string?>.Empty.Add("Target", type.GetDocumentationCommentId());
}
