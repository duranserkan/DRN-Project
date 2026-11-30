namespace DRN.Framework.SharedKernel.Analyzers.Conventions;

internal sealed partial class ConventionFacts
{
    private readonly Dictionary<IAssemblySymbol, Dictionary<string, string>> _referenceKinds = [with(SymbolEqualityComparer.Default)];

    private string DeclaredKind(INamedTypeSymbol type)
    {
        type = type.OriginalDefinition;
        if (type.TypeKind == TypeKind.Error || type.ContainingAssembly is not { } assembly) return "";
        Dictionary<string, string>? kinds = null;
        if (!IsLocal(type))
        {
            if (!_referenceKinds.TryGetValue(assembly, out kinds))
            {
                kinds = ReadReferenceKinds(assembly);
                _referenceKinds.Add(assembly, kinds);
            }
        }
        if (_ownership.Count == 0 && kinds is not { Count: > 0 }) return "";
        if (HasInvalidOwner(type)) return "";
        var name = ConventionSymbols.MetadataName(type);
        var exported = kinds?.GetValueOrDefault(name) ?? "";
        if (!_ownership.TryGetValue(name, out var input)) return exported;
        var local = input.Get(ConventionInputSyntax.KindField);
        if (exported.Length == 0 || exported == local) return local;
        InvalidOwner(type, name, "a consumer redefinition of the producer's entity/value classification", input.Location);
        return "";
    }

    private Dictionary<string, string> ReadReferenceKinds(IAssemblySymbol assembly)
    {
        var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
        if (ReferenceProject(assembly) is null) return kinds;
        const string prefix = ConventionNames.OwnershipMetadataPrefix;
        const string suffix = "." + ConventionInputSyntax.KindField;
        foreach (var (key, value) in AssemblyMetadata(assembly))
        {
            Cancellation.ThrowIfCancellationRequested();
            if (!key.StartsWith(prefix, StringComparison.Ordinal) || !key.EndsWith(suffix, StringComparison.Ordinal) ||
                key.Length <= prefix.Length + suffix.Length || value.Length == 0) continue;
            var name = key[prefix.Length..^suffix.Length];
            if (assembly.GetTypeByMetadataName(name) is not { } type ||
                !SymbolEqualityComparer.Default.Equals(assembly, type.ContainingAssembly)) continue;
            if (value is not (ConventionInputSyntax.EntityField or "Value") ||
                value == "Value" && Symbols.IsPersistenceType(type, Cancellation) ||
                kinds.TryGetValue(name, out var previous) && previous != value)
                InvalidOwner(type, name, "invalid or contradictory producer classification", Microsoft.CodeAnalysis.Location.None);
            else kinds[name] = value;
        }
        return kinds;
    }
}
