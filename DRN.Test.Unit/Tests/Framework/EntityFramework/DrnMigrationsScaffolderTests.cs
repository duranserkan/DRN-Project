using System.Reflection.Emit;
using DRN.Framework.EntityFramework.Context;
using DRN.Nexus.Infra.Databases.NexusIdentity;
using Sample.Infra.Databases.QA;

namespace DRN.Test.Unit.Tests.Framework.EntityFramework;

public sealed class DrnMigrationsScaffolderTests
{
    [Theory]
    [DataInlineUnit("Sample.Infra.Databases.QA", "Sample.Infra", "Published.Library", "Databases.QA")]
    [DataInlineUnit("Sample.Infra", "Sample.Infra", "Sample.Infra", "")]
    [DataInlineUnit("Sample.Infra.Databases.QA", (string?)null, "Sample.Infra", "Databases.QA")]
    [DataInlineUnit("Sample.Infra.Databases.QA", "", "Sample.Infra", "Databases.QA")]
    [DataInlineUnit("Sample.Infra.Databases.QA", "   ", "Sample.Infra", "Databases.QA")]
    [DataInlineUnit("Sample.InfraExtra.QA", "Sample.Infra", "Sample.Infra", "Sample.InfraExtra.QA")]
    [DataInlineUnit("Other.Databases.QA", "Sample.Infra", "Sample.Infra", "Other.Databases.QA")]
    [DataInlineUnit((string?)null, "Sample.Infra", "Sample.Infra", "")]
    public void GetRelativeNamespace_Should_Strip_Declared_Root_Or_Assembly_Fallback(
        string? contextNamespace, string? metadataRoot, string? assemblyName, string expected)
    {
        DrnMigrationsScaffolder.GetRelativeNamespace(contextNamespace, metadataRoot, assemblyName)
            .Should().Be(expected);
    }

    [Fact]
    public void GetRelativeNamespace_Should_Prefer_Assembly_Metadata_When_Assembly_Name_Differs()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Published.Library"), AssemblyBuilderAccess.RunAndCollect);
        var metadataConstructor = typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)])!;
        assembly.SetCustomAttribute(new CustomAttributeBuilder(metadataConstructor, ["DRN.Conventions.RootNamespace", "Sample.Infra"]));
        var context = assembly.DefineDynamicModule("Main")
            .DefineType("Sample.Infra.Databases.QA.TestContext", TypeAttributes.Public, typeof(Microsoft.EntityFrameworkCore.DbContext))
            .CreateType();

        DrnMigrationsScaffolder.GetRelativeNamespace(context).Should().Be("Databases.QA");
    }

    [Fact]
    public void GetRelativeNamespace_Should_Use_Assembly_Metadata_For_Compiled_Contexts()
    {
        DrnMigrationsScaffolder.GetRelativeNamespace(typeof(QAContext)).Should().Be("Databases.QA");
        DrnMigrationsScaffolder.GetRelativeNamespace(typeof(NexusIdentityContext)).Should().Be("Databases.NexusIdentity");
    }
}
