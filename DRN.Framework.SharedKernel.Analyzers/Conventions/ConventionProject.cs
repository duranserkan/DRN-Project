using Microsoft.CodeAnalysis.CSharp;

namespace DRN.Framework.SharedKernel.Analyzers.Conventions;

internal sealed record ConventionProject(bool Enabled, string Name, string Role, string RootNamespace,
    string AssemblyName, ImmutableArray<Diagnostic> Diagnostics)
{
    internal const string MetadataPrefix = "DRN.Conventions.";
    internal const string ProjectLayout = ConventionNames.ProjectLayout;
    internal const string FoldersLayout = ConventionNames.FoldersLayout;

    internal string DomainLayout { get; init; } = ProjectLayout;
    internal string DefaultDomain { get; init; } = "";
    internal bool HasExplicitDomain { get; init; }
    internal string Module { get; init; } = "";

    internal static bool IsRole(string role) => ConventionArchitecture.IsRole(role);

    internal static ConventionProject Read(Compilation compilation, AnalyzerConfigOptions options)
    {
        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        var projectName = Property(options, "MSBuildProjectName");
        if (projectName.Length == 0) projectName = compilation.AssemblyName ?? "";
        var identity = ConventionNames.Read(projectName);
        if (identity.Problem.Length > 0)
            return new(false, "", "", "", compilation.AssemblyName ?? "",
                [InputIssue("MSBuildProjectName", identity.Problem, ConventionNames.ProjectNameFormat)]);
        if (identity.Role.Length == 0)
            return new(false, "", "", "", compilation.AssemblyName ?? "", []);

        var rootNamespace = Property(options, "RootNamespace");
        if (rootNamespace != projectName)
            diagnostics.Add(InputIssue("RootNamespace", "missing or different from the project name", "root namespace equal to " + projectName));
        var assemblyName = compilation.AssemblyName ?? "";
        if (identity.IsSupportProject) return new(false, projectName, "", rootNamespace, assemblyName, diagnostics.ToImmutable());

        var (domainLayout, defaultDomain, hasExplicitDomain) = ReadDomainLayout(options, identity, diagnostics);
        return new(true, projectName, identity.Role, rootNamespace, assemblyName, diagnostics.ToImmutable())
        {
            DomainLayout = domainLayout,
            DefaultDomain = defaultDomain,
            HasExplicitDomain = hasExplicitDomain,
            Module = identity.Module
        };
    }

    private static (string Layout, string Domain, bool Explicit) ReadDomainLayout(AnalyzerConfigOptions options,
        ConventionNames.ProjectIdentity identity, ImmutableArray<Diagnostic>.Builder diagnostics)
    {
        var (layout, domain, explicitDomain, errorKey, errorProblem, errorRemedy) = ConventionNames.ParseDomainLayout(
            identity, Property(options, "DrnDomainLayout"), Property(options, "DrnDomain"));
        if (errorKey.Length > 0)
            diagnostics.Add(InputIssue(errorKey, errorProblem, errorRemedy));
        return (layout, domain, explicitDomain);
    }

    internal static string Property(AnalyzerConfigOptions options, string name) =>
        options.TryGetValue("build_property." + name, out var value) ? value : "";

    internal static bool IsNamespace(string value) => value.Length > 0 &&
        value.Split('.').All(segment => SyntaxFacts.IsValidIdentifier(segment));

    internal static Diagnostic InputIssue(string key, string problem, string remedy, Location? location = null) =>
        Diagnostic.Create(ConventionDiagnosticDescriptors.InvalidInput, location ?? Location.None, key, problem, "Declare one valid " + remedy);

    internal static string NormalizeSeparators(string value) => value.Replace('\\', '/');

    internal static bool IsLogicalPath(string value) => ConventionInputSyntax.IsLogicalPath(value);

    internal static bool IsNamespaceWithin(string value, string parent) =>
        value == parent || value.StartsWith(parent + ".", StringComparison.Ordinal);
}
