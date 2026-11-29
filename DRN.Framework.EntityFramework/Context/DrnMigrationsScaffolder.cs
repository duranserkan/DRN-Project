using System.Reflection;
using Microsoft.EntityFrameworkCore.Migrations.Design;

namespace DRN.Framework.EntityFramework.Context;

/// <summary>
/// Overrides default migration location with context specific location
/// </summary>
/// <param name="dependencies"></param>
public class DrnMigrationsScaffolder(MigrationsScaffolderDependencies dependencies) : MigrationsScaffolder(dependencies)
{
    public override MigrationFiles Save(string projectDir, ScaffoldedMigration migration, string? outputDir, bool dryRun)
    {
        if (string.IsNullOrEmpty(outputDir))
        {
            var relativeNamespace = GetRelativeNamespace(Dependencies.CurrentContext.Context);
            Console.WriteLine($"relative namespace: {relativeNamespace}");
            var relativePathOfDbContext = Path.Combine(relativeNamespace.Split('.'));
            Console.WriteLine($"relative path of DbContext: {relativePathOfDbContext}");
            outputDir = Path.Combine(relativePathOfDbContext, "Migrations");
            Console.WriteLine($"relative output dir: {outputDir}");
        }

        return base.Save(projectDir, migration, outputDir, dryRun);
    }

    public override ScaffoldedMigration ScaffoldMigration(string migrationName, string? rootNamespace, string? subNamespace = null, string? language = null, bool dryRun = false)
    {
        var contextNamespace = GetRelativeNamespace(Dependencies.CurrentContext.Context);
        var relativeNamespaceForMigration = contextNamespace.Length == 0 ? "Migrations" : contextNamespace + ".Migrations";
        return base.ScaffoldMigration(migrationName, rootNamespace, subNamespace ?? relativeNamespaceForMigration, language, dryRun);
    }

    internal static string GetRelativeNamespace(DbContext dbContext) => GetRelativeNamespace(dbContext.GetType());

    internal static string GetRelativeNamespace(Type dbContextType)
    {
        var assembly = dbContextType.Assembly;
        var metadataRoot = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "DRN.Conventions.RootNamespace")?.Value;
        return GetRelativeNamespace(dbContextType.Namespace, metadataRoot, assembly.GetName().Name);
    }

    internal static string GetRelativeNamespace(string? contextNamespace, string? metadataRoot, string? assemblyName)
    {
        var root = string.IsNullOrWhiteSpace(metadataRoot) ? assemblyName ?? "" : metadataRoot;
        var current = contextNamespace ?? "";
        if (current == root) return "";
        return current.StartsWith(root + ".", StringComparison.Ordinal)
            ? current[(root.Length + 1)..] : current;
    }
}
