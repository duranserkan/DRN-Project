using Microsoft.CodeAnalysis.CSharp;

namespace DRN.Framework.SharedKernel.Analyzers.Conventions;

internal sealed record ConventionProject(bool Enabled, string Name, string Role, string RootNamespace,
    string AssemblyName, ImmutableArray<Diagnostic> Diagnostics)
{
    internal const string ProjectLayout = ConventionNames.ProjectLayout;
    internal const string FoldersLayout = ConventionNames.FoldersLayout;

    internal string DomainLayout { get; init; } = ProjectLayout;
    internal string DefaultDomain { get; init; } = "";
    internal string Module { get; init; } = "";

    internal static bool IsRole(string role) => ConventionArchitecture.IsRole(role);

    internal static ConventionProject Read(Compilation compilation, AnalyzerConfigOptions options)
        => Create(compilation.AssemblyName ?? "", Property(options, "MSBuildProjectName"),
            Property(options, "RootNamespace"), Property(options, "DrnDomainLayout"));

    internal static ConventionProject Create(string assemblyName, string projectName, string rootNamespace, string domainLayout)
    {
        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        if (projectName.Length == 0) projectName = assemblyName;
        var identity = ConventionNames.Read(projectName);
        if (identity.Problem.Length > 0)
            return new(false, "", "", "", assemblyName,
                [InputIssue("MSBuildProjectName", identity.Problem, ConventionNames.ProjectNameFormat)]);
        if (identity.Role.Length == 0)
            return new(false, "", "", "", assemblyName, []);

        if (rootNamespace != projectName)
            diagnostics.Add(InputIssue("RootNamespace", "missing or different from the project name", "root namespace equal to " + projectName));
        if (identity.IsSupportProject) return new(false, projectName, "", rootNamespace, assemblyName, diagnostics.ToImmutable());

        var layout = ConventionNames.ParseDomainLayout(domainLayout);
        if (layout is null)
            diagnostics.Add(InputIssue("DrnDomainLayout", "malformed", "layout value of 'Project' or 'Folders'"));
        return new(true, projectName, identity.Role, rootNamespace, assemblyName, diagnostics.ToImmutable())
        {
            DomainLayout = layout ?? "",
            DefaultDomain = layout == ProjectLayout ? identity.DefaultDomain : "",
            Module = identity.Module
        };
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
