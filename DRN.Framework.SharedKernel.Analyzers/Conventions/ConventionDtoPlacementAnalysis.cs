using DRN.Framework.SharedKernel.Analyzers.Conventions.Projections;
using Microsoft.CodeAnalysis.Operations;

namespace DRN.Framework.SharedKernel.Analyzers.Conventions;

internal static class ConventionDtoPlacementAnalysis
{
    internal const string RequestSuffix = "Request";
    internal const string ResponseSuffix = "Response";

    internal static int MessageStemLength(string name)
    {
        if (name.EndsWith(RequestSuffix, StringComparison.Ordinal)) return name.Length - RequestSuffix.Length;
        if (name.EndsWith(ResponseSuffix, StringComparison.Ordinal)) return name.Length - ResponseSuffix.Length;
        return 0;
    }

    internal static void CheckDtoPlacement(
        ConventionFacts facts, INamedTypeSymbol dto, ConventionContractMessages messages)
    {
        var owner = facts.Owner(dto);
        var group = ConventionNames.DtoStem(dto.Name);
        var location = facts.Location(dto);
        if (ConventionBoundaryAnalysis.IsPublic(dto) && location.IsInSource)
            messages.AddDto(dto, owner, group);
        if (facts.HasInvalidOwner(dto)) return;
        // DRNSTRUCTURE001 independently verifies each declaration's logical folder against its namespace.
        if (location != Location.None && !InDtoNamespace(facts, dto, owner, group))
            ConventionBoundaryAnalysis.Report(facts, ConventionDiagnosticDescriptors.DtoFolder, dto, location, dto.Name, group);
    }

    internal static void CheckMapper(
        ConventionFacts facts, INamedTypeSymbol entity, Lazy<ClassificationContract?> classifications)
    {
        var owner = facts.Owner(entity);
        if (facts.HasInvalidOwner(entity)) return;
        var group = ConventionNames.EntityStem(entity.Name);
        var expectedDtoName = group + "Dto";
        var method = FindParameterlessPublicToDto(entity);
        var overridesEntityToDto = method is { IsOverride: true } &&
            ConventionSymbols.Same(RoslynSymbolHelpers.RootOverriddenMethod(method).ContainingType, facts.Symbols.Entity);
        var returnType = method?.ReturnType;
        var returnsDto = method is not null &&
            returnType is INamedTypeSymbol result &&
            facts.Symbols.IsKnown(result, facts.Symbols.Dto, facts.Cancellation);
        var creation = returnsDto ? GetConstruction(facts, method!) : null;

        var hasValidDtoConstruction = overridesEntityToDto &&
            creation?.Type is INamedTypeSymbol dto &&
            SymbolEqualityComparer.Default.Equals(dto, returnType) &&
            ConstructsWithEntity(facts, creation) &&
            dto.Name == expectedDtoName &&
            IsPublicDtoType(dto) &&
            InDtoNamespace(facts, dto, owner, group);
        if (!hasValidDtoConstruction)
            ConventionBoundaryAnalysis.Report(facts, ConventionDiagnosticDescriptors.EntityDto, entity,
                facts.Location(entity), entity.Name, expectedDtoName);

        if (creation?.Type is INamedTypeSymbol projected &&
            facts.Symbols.IsKnown(projected, facts.Symbols.Dto, facts.Cancellation) &&
            classifications.Value is { } contract)
            ResponseProjectionAnalysis.CheckDtoInitializerProjection(facts, entity, projected, creation, contract);
    }

    private static IMethodSymbol? FindParameterlessPublicToDto(INamedTypeSymbol entity)
    {
        foreach (var member in entity.GetMembers("ToDto"))
        {
            if (member is IMethodSymbol { IsStatic: false, Arity: 0, Parameters.Length: 0, DeclaredAccessibility: Accessibility.Public } method)
                return method;
        }
        return null;
    }

    private static bool InDtoNamespace(ConventionFacts facts, INamedTypeSymbol dto, ConventionOwner? expectedOwner, string group)
    {
        if (expectedOwner is null || facts.Role(dto).Role != ConventionArchitecture.Contract) return false;
        var dtoOwner = facts.Owner(dto);
        if (dtoOwner is null || !expectedOwner.MatchesAcrossLayers(dtoOwner)) return false;
        return facts.NamespaceName(dto.ContainingNamespace) == facts.Role(dto).Namespace + "." + dtoOwner.NamespacePrefix + "." + group;
    }

    [SuppressMessage("SonarQube", "S3267", Justification = "Scanning TypeArguments directly avoids boxing ImmutableArray and allocating a predicate delegate during recursive DTO checks.")]
    private static bool IsPublicDtoType(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array) return IsPublicDtoType(array.ElementType);
        if (type is IDynamicTypeSymbol) return true;
        if (type is not INamedTypeSymbol named || named.DeclaredAccessibility != Accessibility.Public) return false;
        foreach (var argument in named.TypeArguments)
        {
            if (!IsPublicDtoType(argument)) return false;
        }
        return named.ContainingType is null || IsPublicDtoType(named.ContainingType);
    }

    private static IObjectCreationOperation? GetConstruction(ConventionFacts facts, IMethodSymbol method)
    {
        foreach (var reference in (method.PartialImplementationPart ?? method).DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax(facts.Cancellation) is not MethodDeclarationSyntax syntax) continue;
            var expression = syntax.ExpressionBody?.Expression ??
                (syntax.Body?.Statements is [ReturnStatementSyntax statement] ? statement.Expression : null);
            if (expression is null) continue;
            if (facts.SemanticModel(syntax.SyntaxTree).GetOperation(expression, facts.Cancellation)
                is IObjectCreationOperation creation)
                return creation;
        }
        return null;
    }

    private static bool ConstructsWithEntity(ConventionFacts facts, IObjectCreationOperation creation)
    {
        // The operation also contains compiler-supplied arguments for omitted optional parameters.
        var arguments = creation.Arguments;
        if (arguments.Length == 0 || arguments[0].ArgumentKind != ArgumentKind.Explicit) return false;
        for (var i = 1; i < arguments.Length; i++)
        {
            if (arguments[i].ArgumentKind != ArgumentKind.DefaultValue) return false;
        }
        var value = arguments[0].Value;
        while (value is IConversionOperation { Conversion.IsReference: true } conversion) value = conversion.Operand;
        var passesThis = value is IInstanceReferenceOperation
            { Syntax: ThisExpressionSyntax, ReferenceKind: InstanceReferenceKind.ContainingTypeInstance };
        return passesThis && ConventionSymbols.Same(arguments[0].Parameter?.Type, facts.Symbols.Entity);
    }
}
