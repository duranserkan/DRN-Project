using DRN.Framework.SharedKernel.Analyzers.Conventions;
using static DRN.Test.Analyzer.Tests.ClassificationTestFixture;

namespace DRN.Test.Analyzer.Tests;

public sealed class ConventionInfrastructureRulesTests
{
    private static MetadataReference Framework => AnalyzerTestCompilation.EntityFrameworkReference;
    private static MetadataReference Utils => AnalyzerTestCompilation.UtilsReference;

    [Theory]
    [DataInlineUnit("Repositories", "Databases/QA/Repositories/Types.cs", false)]
    [DataInlineUnit("Order", "Databases/QA/Order/Types.cs", true)]
    [DataInlineUnit("Repositories.Order", "Databases/QA/Repositories/Order/Types.cs", true)]
    [DataInlineUnit("Configurations", "Databases/QA/Configurations/Types.cs", true)]
    [DataInlineUnit("Repositories", "QA/Repositories/Types.cs", true)]
    public void Repository_Implementations_Should_Belong_Directly_In_Repositories(string ns, string path, bool invalid)
    {
        var compilation = Compilation(DatabaseContext, "Context.cs").AddSyntaxTrees(CSharpSyntaxTree.ParseText($$"""
            namespace Sample.Infra.Databases.QA.{{ns}};
            public class OrderEntity : DRN.Framework.SharedKernel.Domain.AggregateRoot { public override DRN.Framework.SharedKernel.Domain.Dto ToDto() => new(this); }
            public class OrderRepository(QAContext context, DRN.Framework.Utils.Entity.IEntityUtils utils)
                : DRN.Framework.EntityFramework.Domain.SourceKnownRepository<QAContext, OrderEntity>(context, utils);
            """, path: "Types.cs"));
        var facts = Facts(compilation, [PathInput("Context.cs", "Databases/QA/Context.cs"), PathInput("Types.cs", path)]);
        ConventionInfrastructureAnalysis.Analyze(facts);
        AssertFolder(facts, invalid);
    }

    [Theory]
    [DataInlineUnit("QA", false)]
    [DataInlineUnit("Sales", true)]
    [DataInlineUnit("Another", true)]
    public void A_Repository_With_A_Local_Context_Should_Use_Its_Database_Owner(string repoOwner, bool misplaced)
    {
        var domain = Compilation("""
            namespace Sample.Domain.Sales.Order;
            public class OrderEntity : DRN.Framework.SharedKernel.Domain.AggregateRoot { public override DRN.Framework.SharedKernel.Domain.Dto ToDto() => new(this); }
            """).WithAssemblyName("Sample.Domain");
        domain.AssertNoCompilerErrors();
        var compilation = Compilation(DatabaseContext, "Context.cs").AddReferences(domain.ToMetadataReference()).AddSyntaxTrees(CSharpSyntaxTree.ParseText($$"""
            using Sample.Domain.Sales.Order;
            using Sample.Infra.Databases.QA;
            namespace Sample.Infra.Databases.{{repoOwner}}.Repositories;
            public class OrderRepository(QAContext context, DRN.Framework.Utils.Entity.IEntityUtils utils)
                : DRN.Framework.EntityFramework.Domain.SourceKnownRepository<QAContext, OrderEntity>(context, utils);
            """, path: "Repo.cs"));
        var facts = Facts(compilation, [PathInput("Context.cs", "Databases/QA/Context.cs"),
            PathInput("Repo.cs", $"Databases/{repoOwner}/Repositories/Repo.cs")]);
        ConventionInfrastructureAnalysis.Analyze(facts);
        AssertFolder(facts, misplaced);
        if (misplaced) facts.Diagnostics.Single().GetMessage().Should().Contain("Databases/QA/Repositories");
    }

    [Theory]
    [DataInlineUnit("QA", "Configurations", false)]
    [DataInlineUnit("QA", "Configurations.Order", true)]
    [DataInlineUnit("Sales", "Configurations", false)]
    public void A_Configuration_With_A_Local_Context_Should_Use_Its_Database_Owner(string configOwner, string area, bool misplaced)
    {
        var domain = Compilation("""
            namespace Sample.Domain.Sales.Order;
            public class OrderEntity : DRN.Framework.SharedKernel.Domain.AggregateRoot { public override DRN.Framework.SharedKernel.Domain.Dto ToDto() => new(this); }
            """).WithAssemblyName("Sample.Domain");
        domain.AssertNoCompilerErrors();
        var compilation = Compilation(DatabaseContext, "Context.cs").AddReferences(domain.ToMetadataReference()).AddSyntaxTrees(CSharpSyntaxTree.ParseText($$"""
            using Sample.Domain.Sales.Order;
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Metadata.Builders;
            namespace Sample.Infra.Databases.{{configOwner}}.{{area}};
            public class OrderConfig : IEntityTypeConfiguration<OrderEntity>
            {
                public void Configure(EntityTypeBuilder<OrderEntity> builder) { }
            }
            """, path: "Config.cs"));
        var inputs = ImmutableArray.CreateBuilder<ConventionInput>();
        inputs.Add(PathInput("Context.cs", "Databases/QA/Context.cs"));
        inputs.Add(PathInput("Config.cs", $"Databases/{configOwner}/{area.Replace('.', '/')}/Config.cs"));
        var facts = Facts(compilation, inputs.ToImmutable());
        ConventionInfrastructureAnalysis.Analyze(facts);
        AssertFolder(facts, misplaced);
        if (misplaced) facts.Diagnostics.Single().GetMessage().Should().Contain("Databases/QA/Configurations");
    }

    [Theory]
    [DataInlineUnit("OrderConfig", "Configurations", "Databases/QA/Configurations/Types.cs", false, false)]
    [DataInlineUnit("OrderConfiguration", "Configurations", "Databases/QA/Configurations/Types.cs", true, false)]
    [DataInlineUnit("OrderConfig", "Configurations.Order", "Databases/QA/Configurations/Order/Types.cs", false, true)]
    [DataInlineUnit("OrderConfig", "Repositories", "Databases/QA/Configurations/Types.cs", false, true)]
    [DataInlineUnit("OrderConfig", "Configurations", "Databases/QA/Configurations/Order/Types.cs", false, true)]
    [DataInlineUnit("OrderConfig", "Order", "Databases/QA/Order/Types.cs", false, true)]
    public void Configurations_Should_Use_Config_Suffix_And_Flat_Configurations_Folder(string name, string ns, string path,
        bool invalidName, bool invalidFolder)
    {
        var facts = Facts($$"""
            namespace Sample.Infra.Databases.QA.{{ns}};
            public class OrderEntity;
            public class {{name}} : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<OrderEntity>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<OrderEntity> builder) { }
            }
            """, path);
        ConventionNamingAnalysis.Analyze(facts);
        ConventionInfrastructureAnalysis.Analyze(facts);
        facts.Diagnostics.Count(item => item.Id == "DRNSTRUCTURE004").Should().Be(invalidName ? 1 : 0);
        facts.Diagnostics.Count(item => item.Id == "DRNSTRUCTURE006").Should().Be(invalidFolder ? 1 : 0);
        facts.Diagnostics.Should().HaveCount((invalidName ? 1 : 0) + (invalidFolder ? 1 : 0));
    }

    [Theory]
    [DataInlineUnit("Sales", false)]
    [DataInlineUnit("Billing", true)]
    public void Configurations_Should_Use_The_Exact_Domain_Owner_Of_Same_Named_Entities(string boundOwner, bool misplaced)
    {
        var domain = Compilation("""
            namespace Sample.Domain.Sales.Order { public class OrderEntity; }
            namespace Sample.Domain.Billing.Order { public class OrderEntity; }
            """).WithAssemblyName("Sample.Domain");
        domain.AssertNoCompilerErrors();
        var compilation = Compilation($$"""
            using Sample.Domain.{{boundOwner}}.Order;
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Metadata.Builders;
            namespace Sample.Infra.Databases.Sales.Configurations;
            public class OrderConfig : IEntityTypeConfiguration<OrderEntity>
            {
                public void Configure(EntityTypeBuilder<OrderEntity> builder) { }
            }
            """, "Config.cs").AddReferences(domain.ToMetadataReference());
        var facts = Facts(compilation, [PathInput("Config.cs", "Databases/Sales/Configurations/OrderConfig.cs")]);
        ConventionInfrastructureAnalysis.Analyze(facts);
        AssertFolder(facts, misplaced);
        if (misplaced) facts.Diagnostics.Single().GetMessage().Should().Contain("Databases/Billing/Configurations");
    }

    [Theory]
    [DataInlineUnit("Configurations", "Config", false)]
    [DataInlineUnit("Configurations.Archive", "Config", true)]
    [DataInlineUnit("Repositories", "Store", false)]
    [DataInlineUnit("Repositories.Archive", "Store", true)]
    public void Closed_Structs_Should_Follow_Their_Resolved_Database_Role(string area, string kind, bool invalid)
    {
        var domain = Compilation("namespace Sample.Domain.QA.Order; public interface IOrderRepository; public class Order;")
            .WithAssemblyName("Sample.Domain");
        var declaration = kind == "Store" ? "public readonly struct OrderStore : IOrderRepository;" : """
            public readonly struct OrderConfig : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<Order>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Order> builder) { }
            }
            """;
        var compilation = Compilation($$"""
            using Sample.Domain.QA.Order;
            namespace Sample.Infra.Databases.QA.{{area}};
            {{declaration}}
            """, "Struct.cs").AddReferences(domain.ToMetadataReference());
        var facts = Facts(compilation, [PathInput("Struct.cs", "Databases/QA/" + area.Replace('.', '/') + "/Struct.cs")]);
        ConventionInfrastructureAnalysis.Analyze(facts);
        AssertFolder(facts, invalid);
    }

    [Theory]
    [DataInlineUnit("Sales.Repositories", false)]
    [DataInlineUnit("Sales.Repositories.Archive", true)]
    [DataInlineUnit("Management.Repositories", true)]
    public void A_Domain_Repository_Port_Should_Place_Only_Its_Implementation_In_The_Owners_Repositories(string area, bool misplaced)
    {
        var domain = Compilation("namespace Sample.Domain.Sales.Pictures; public interface IPictureRepository;")
            .WithAssemblyName("Sample.Domain");
        var repository = Compilation($$"""
            namespace Sample.Infra.Databases.{{area}};
            public class PictureStore : Sample.Domain.Sales.Pictures.IPictureRepository;
            public class UnrelatedRepository;
            """, "Store.cs").AddReferences(domain.ToMetadataReference());
        var facts = Facts(repository, [PathInput("Store.cs", "Databases/" + area.Replace('.', '/') + "/Store.cs")]);
        ConventionInfrastructureAnalysis.Analyze(facts);
        AssertFolder(facts, misplaced);
        if (misplaced) facts.Diagnostics.Single().GetMessage().Should().Contain("Place 'PictureStore' in 'Databases/Sales/Repositories'");
    }

    [Theory]
    [DataInlineUnit("Configurations", false)]
    [DataInlineUnit("Configurations.Entry", true)]
    public void Folders_Layout_Should_Keep_The_Domain_And_Subdomain_Before_Each_Flat_Role(string area, bool misplaced)
    {
        var compilation = Compilation($$"""
            namespace Sample.Infra.Databases.Billing.Sales.{{area}};
            public class First;
            public class Second;
            public class BothConfig : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<First>, Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<Second>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<First> builder) { }
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Second> builder) { }
            }
            """, "Both.cs").WithAssemblyName("Sample.Infra").AddReferences(Framework, Utils);
        compilation.AssertNoCompilerErrors();
        var project = new ConventionProject(true, "Sample.Infra", "Infra", "Sample.Infra", "Sample.Infra", [])
            { DomainLayout = ConventionProject.FoldersLayout };
        var facts = new ConventionFacts(compilation, project,
            new([PathInput("Both.cs", "Databases/Billing/Sales/" + area.Replace('.', '/') + "/Both.cs")], []),
            AnalyzerTestCompilation.EmptyOptionsProvider, CancellationToken.None);
        ConventionInfrastructureAnalysis.Analyze(facts);
        AssertFolder(facts, misplaced);
        if (misplaced) facts.Diagnostics.Single().GetMessage().Should().Contain("Databases/Billing/Sales/Configurations");
    }

    [Theory]
    [DataInlineUnit("QAContext", "QAContextOptions", false)]
    [DataInlineUnit("QAContext", "QAContextNpgsqlDbContextOptionsAttribute", false)]
    [DataInlineUnit("QAContext", "QAContextNpgsqlDbContextOptions", false)]
    [DataInlineUnit("QAContext", "OtherContextOptionsAttribute", true)]
    [DataInlineUnit("QAContext", "QAContextSettingsAttribute", true)]
    [DataInlineUnit("QADbContext", "QADbContextOptions", false)]
    [DataInlineUnit("QADbContext", "QADbContextNpgsqlDbContextOptionsAttribute", false)]
    [DataInlineUnit("QADbContext", "QAContextOptionsAttribute", true)]
    public void Custom_Options_Should_Start_With_Context_And_End_With_Options(string contextName, string name, bool invalid)
    {
        var facts = Facts($$"""
            namespace Sample.Infra.Databases.QA;
            public class {{name}} : DRN.Framework.EntityFramework.Attributes.NpgsqlDbContextOptionsAttribute;
            [{{name}}]
            public class {{contextName}}() : DRN.Framework.EntityFramework.Context.DrnContext<{{contextName}}>(null);
            """, "Databases/QA/Types.cs");
        ConventionInfrastructureAnalysis.Analyze(facts);
        if (!invalid) facts.Diagnostics.Should().BeEmpty();
        else facts.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNSTRUCTURE007");
    }

    [Theory]
    [DataInlineUnit("Migrations", "Databases/QA/Migrations/Snapshot.cs", false, false)]
    [DataInlineUnit("Migrations", "Databases/QA/Other/Snapshot.cs", false, true)]
    [DataInlineUnit("Other", "Databases/QA/Migrations/Snapshot.cs", false, true)]
    [DataInlineUnit("Migrations", "Databases/QA/Other/Snapshot.cs", true, true)]
    [DataInlineUnit("Migrations.Order", "Databases/QA/Migrations/Order/Snapshot.cs", true, true)]
    public void Drn_Snapshots_Should_Use_Migrations_Including_Generated_Artifacts(string ns, string path, bool generated, bool invalid)
    {
        var compilation = Compilation("""
            namespace Sample.Infra.Databases.QA;
            public class QAContextNpgsqlDbContextOptionsAttribute : DRN.Framework.EntityFramework.Attributes.NpgsqlDbContextOptionsAttribute;
            [QAContextNpgsqlDbContextOptions]
            public class QAContext() : DRN.Framework.EntityFramework.Context.DrnContext<QAContext>(null);
            """, "Context.cs").AddSyntaxTrees(CSharpSyntaxTree.ParseText((generated ? "// <auto-generated/>\n" : "") + $$"""
            namespace Sample.Infra.Databases.QA.{{ns}};
            [Microsoft.EntityFrameworkCore.Infrastructure.DbContext(typeof(Sample.Infra.Databases.QA.QAContext))]
            public class QAContextModelSnapshot : Microsoft.EntityFrameworkCore.Infrastructure.ModelSnapshot
            {
                protected override void BuildModel(Microsoft.EntityFrameworkCore.ModelBuilder builder) { }
            }
            """, path: "Linked/Snapshot.cs"));
        var facts = Facts(compilation, [PathInput("Context.cs", "Databases/QA/Context.cs"), PathInput("Linked/Snapshot.cs", path)]);
        ConventionInfrastructureAnalysis.Analyze(facts);
        AssertFolder(facts, invalid);
        if (generated && invalid) facts.Diagnostics.Single().Location.SourceTree!.FilePath.Should().Be("Context.cs");
    }

    private static void AssertFolder(ConventionFacts facts, bool invalid)
    {
        if (invalid) facts.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNSTRUCTURE006");
        else facts.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("Databases/QA/Migrations/Initial.cs", false)]
    [DataInlineUnit("Databases/QA/Initial.cs", true)]
    public void Drn_Migrations_Should_Use_Migrations_Folder(string path, bool invalid)
    {
        var compilation = Compilation(DatabaseContext, "Context.cs").AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            namespace Sample.Infra.Databases.QA.Migrations
            {
                [Microsoft.EntityFrameworkCore.Infrastructure.DbContext(typeof(Sample.Infra.Databases.QA.QAContext))]
                public class Initial : Microsoft.EntityFrameworkCore.Migrations.Migration
                {
                    protected override void Up(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder builder) { }
                    protected override void Down(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder builder) { }
                }
            }
            """, path: "Migration.cs"));
        var facts = Facts(compilation, [PathInput("Context.cs", "Databases/QA/Context.cs"), PathInput("Migration.cs", path)]);
        ConventionInfrastructureAnalysis.Analyze(facts);
        AssertFolder(facts, invalid);
    }

    [Theory]
    [DataInlineUnit("Migrations", "Migrations", false)]
    [DataInlineUnit("Migrations/Archive", "Migrations", true)]
    [DataInlineUnit("Migrations", "Migrations/Archive", true)]
    public void Designer_Context_Attribute_Should_Validate_Both_Migration_Partials(string handwritten, string designer, bool invalid)
    {
        var compilation = Compilation(DatabaseContext, "Context.cs").AddSyntaxTrees(
            CSharpSyntaxTree.ParseText("""
                namespace Sample.Infra.Databases.QA.Migrations;
                public partial class Initial : Microsoft.EntityFrameworkCore.Migrations.Migration
                {
                    protected override void Up(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder builder) { }
                    protected override void Down(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder builder) { }
                }
                """, path: "Initial.cs"),
            CSharpSyntaxTree.ParseText("""
                // <auto-generated/>
                namespace Sample.Infra.Databases.QA.Migrations;
                [Microsoft.EntityFrameworkCore.Infrastructure.DbContext(typeof(Sample.Infra.Databases.QA.QAContext))]
                public partial class Initial;
                """, path: "Initial.Designer.cs"));
        var facts = Facts(compilation, [PathInput("Context.cs", "Databases/QA/Context.cs"),
            PathInput("Initial.cs", $"Databases/QA/{handwritten}/Initial.cs"),
            PathInput("Initial.Designer.cs", $"Databases/QA/{designer}/Initial.Designer.cs")]);
        ConventionInfrastructureAnalysis.Analyze(facts);
        AssertFolder(facts, invalid);
    }

    [Theory]
    [DataInlineUnit("", true)]
    [DataInlineUnit("[QAContextNpgsqlDbContextOptions]", false)]
    [DataInlineUnit("[Lookalike]", true)]
    [DataInlineUnit("[DRN.Framework.EntityFramework.Attributes.DrnContextDefaults]", true)]
    public void Concrete_Context_Should_Declare_Real_Custom_Options(string attribute, bool missing)
    {
        var facts = Facts($$"""
            namespace Sample.Infra.Databases.QA;
            public class QAContextNpgsqlDbContextOptionsAttribute : DRN.Framework.EntityFramework.Attributes.NpgsqlDbContextOptionsAttribute;
            public class LookalikeAttribute : System.Attribute;
            {{attribute}}
            public class QAContext() : DRN.Framework.EntityFramework.Context.DrnContext<QAContext>(null);
            """, "Databases/QA/Types.cs");
        ConventionInfrastructureAnalysis.Analyze(facts);
        if (!missing) facts.Diagnostics.Should().BeEmpty();
        else
        {
            var diagnostic = facts.Diagnostics.Should().ContainSingle().Which;
            diagnostic.Id.Should().Be("DRNPERSISTENCE009");
            diagnostic.Severity.Should().Be(DiagnosticSeverity.Warning);
            diagnostic.Properties["Target"].Should().Be("T:Sample.Infra.Databases.QA.QAContext");
            diagnostic.GetMessage().Should().Contain("QAContextNpgsqlDbContextOptionsAttribute");
            diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan).Should().Be("QAContext");
        }
    }

    [Theory]
    [DataInlineUnit("", true)]
    [DataInlineUnit("[QAContextNpgsqlDbContextOptions]", false)]
    public void Inherited_Custom_Options_Should_Not_Replace_A_Direct_Declaration(string attribute, bool missing)
    {
        var facts = Facts($$"""
            namespace Sample.Infra.Databases.QA;
            public class QAContextNpgsqlDbContextOptionsAttribute : DRN.Framework.EntityFramework.Attributes.NpgsqlDbContextOptionsAttribute;
            [QAContextNpgsqlDbContextOptions]
            public abstract class ContextBase<T>() : DRN.Framework.EntityFramework.Context.DrnContext<T>(null)
                where T : DRN.Framework.EntityFramework.Context.DrnContext<T>, new();
            {{attribute}}
            public class QAContext : ContextBase<QAContext>;
            """, "Databases/QA/Types.cs");
        ConventionInfrastructureAnalysis.Analyze(facts);
        facts.Diagnostics.Count(item => item.Id == "DRNPERSISTENCE009").Should().Be(missing ? 1 : 0);
        facts.Diagnostics.Should().OnlyContain(item => item.Id == "DRNPERSISTENCE009");
    }

    [Fact]
    public void Abstract_Open_And_Unrelated_Contexts_Should_Not_Require_Options()
    {
        var facts = Facts("""
            namespace Sample.Infra.Databases.QA;
            public abstract class ContextBase<T>() : DRN.Framework.EntityFramework.Context.DrnContext<T>(null)
                where T : DRN.Framework.EntityFramework.Context.DrnContext<T>, new();
            public class OpenContext<T>() : DRN.Framework.EntityFramework.Context.DrnContext<OpenContext<T>>(null);
            public class PlainContext : Microsoft.EntityFrameworkCore.DbContext;
            public class OtherContext;
            """, "Databases/QA/Types.cs");
        ConventionInfrastructureAnalysis.Analyze(facts);
        facts.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void Options_On_Another_Partial_Declaration_Should_Count_Through_Indirect_Inheritance()
    {
        var compilation = Compilation("""
            namespace Sample.Infra.Databases.QA;
            public abstract class OptionsBaseAttribute : DRN.Framework.EntityFramework.Attributes.NpgsqlDbContextOptionsAttribute;
            public class QAContextNpgsqlDbContextOptionsAttribute : OptionsBaseAttribute;
            public partial class QAContext() : DRN.Framework.EntityFramework.Context.DrnContext<QAContext>(null);
            """, "Context.cs").AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            namespace Sample.Infra.Databases.QA;
            [QAContextNpgsqlDbContextOptions]
            public partial class QAContext;
            """, path: "Options.cs"));
        var facts = Facts(compilation, [PathInput("Context.cs", "Databases/QA/Context.cs"), PathInput("Options.cs", "Databases/QA/Options.cs")]);
        ConventionInfrastructureAnalysis.Analyze(facts);
        facts.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void Identity_Context_Should_Also_Require_Direct_Custom_Options()
    {
        var facts = Facts("""
            namespace Sample.Infra.Databases.QA;
            public class QAContext() : DRN.Framework.EntityFramework.Context.Identity.DrnContextIdentity<QAContext, Microsoft.AspNetCore.Identity.IdentityUser>(null);
            """, "Databases/QA/Context.cs");
        ConventionInfrastructureAnalysis.Analyze(facts);
        facts.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNPERSISTENCE009");
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Inherited_Misnamed_Options_Should_Report_On_Derived_Context_And_Allow_Narrow_Suppression(bool suppressed)
    {
        var suppression = suppressed
            ? "[System.Diagnostics.CodeAnalysis.SuppressMessage(\"DRN.Conventions.Context\", \"DRNSTRUCTURE007\", Justification = \"Reviewed inherited options name.\")]\n"
            : "";
        var facts = Facts($$"""
            namespace Sample.Infra.Databases.QA;
            public class LegacyOptionsAttribute : DRN.Framework.EntityFramework.Attributes.NpgsqlDbContextOptionsAttribute;
            public class QAContextNpgsqlDbContextOptionsAttribute : DRN.Framework.EntityFramework.Attributes.NpgsqlDbContextOptionsAttribute;
            [LegacyOptions]
            public abstract class LegacyContextBase : DRN.Framework.EntityFramework.Context.DrnContext<QAContext>
            {
                protected LegacyContextBase(Microsoft.EntityFrameworkCore.DbContextOptions<QAContext> options) : base(options) { }
            }
            {{suppression}}[QAContextNpgsqlDbContextOptions]
            public class QAContext : LegacyContextBase
            {
                public QAContext(Microsoft.EntityFrameworkCore.DbContextOptions<QAContext> options) : base(options) { }
                public QAContext() : base(null) { }
            }
            """, "Databases/QA/QAContext.cs");
        ConventionInfrastructureAnalysis.Analyze(facts);
        var inheritedDiagnostic = facts.Diagnostics.Where(item => item.Id == "DRNSTRUCTURE007").Should().ContainSingle().Which;
        (await inheritedDiagnostic.Location.SourceTree!.GetTextAsync()).ToString(inheritedDiagnostic.Location.SourceSpan).Should().Be("QAContext");

        var analyzerCompilation = ConventionTestDependencies.WithModule((CSharpCompilation)facts.Compilation);
        var inputs = new AnalyzerOptions([new ProjectDiagnosticRulesTests.RuleFile(ConventionInputs.FileName, """
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Path("Models.cs", LogicalPath = "Databases/QA/QAContext.cs")]
            [assembly: DRN.Conventions.Reference("Inventory", Stage = "Complete")]
            """)], AnalyzerTestCompilation.EmptyOptionsProvider);
        var diagnostics = await AnalyzerTestCompilation.Analyze(analyzerCompilation, new SourceKnownConventionAnalyzer(), inputs);
        diagnostics.Should().NotContain(item => item.Id == "AD0001" || item.Id == "DRNCONVENTIONEXCEPTION001" || item.Id == "DRNPERSISTENCE009");
        diagnostics.Where(item => item.Id == "DRNSTRUCTURE007").Should().HaveCount(suppressed ? 0 : 1);
    }

    private static ConventionFacts Facts(string source, string path) =>
        Facts(Compilation(source), [PathInput("Models.cs", path)]);

    private const string DatabaseContext = """
        namespace Sample.Infra.Databases.QA;
        public class QAContextNpgsqlDbContextOptionsAttribute : DRN.Framework.EntityFramework.Attributes.NpgsqlDbContextOptionsAttribute;
        [QAContextNpgsqlDbContextOptions]
        public class QAContext() : DRN.Framework.EntityFramework.Context.DrnContext<QAContext>(null);
        """;

    [Theory]
    [DataInlineUnit("Databases.QA", "Databases/QA/Types.cs", true)]
    [DataInlineUnit("Databases.QA", "QA/Types.cs", false)]
    [DataInlineUnit("QA", "QA/Types.cs", false)]
    [DataInlineUnit("Databases.QA", "Databases/Other/Types.cs", false)]
    public void Context_And_Own_Options_Should_Share_The_Database_Owner(string ns, string path, bool valid)
    {
        var facts = Facts(DatabaseContext.Replace("Databases.QA", ns, StringComparison.Ordinal), path);
        ConventionInfrastructureAnalysis.Analyze(facts);
        facts.Diagnostics.Count(item => item.Id == "DRNSTRUCTURE006").Should().Be(valid ? 0 : 2);
    }

    [Theory]
    [DataInlineUnit("Folders", "Project", "Billing.Infra", "QA", "Billing.QA", false)]
    [DataInlineUnit("Folders", "Project", "Billing.Infra", "QA", "QA", true)]
    [DataInlineUnit("Project", "Folders", "Platform.Infra", "Billing.QA", "QA", false)]
    [DataInlineUnit("Project", "Folders", "Platform.Infra", "Billing.QA", "Billing.QA", true)]
    public void Cross_Project_Migration_Should_Follow_The_Local_Projects_Domain_Layout(
        string localLayout, string externalLayout, string externalProject, string externalArea, string migrationArea, bool invalid)
    {
        var external = Compilation($$"""
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.ProjectName", "{{externalProject}}")]
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.RootNamespace", "{{externalProject}}")]
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.DomainLayout", "{{externalLayout}}")]
            namespace {{externalProject}}.Databases.{{externalArea}};
            public class QAContext() : DRN.Framework.EntityFramework.Context.DrnContext<QAContext>(null);
            """).WithAssemblyName(externalProject).AddReferences(Framework, Utils);
        external.AssertNoCompilerErrors();

        var localPath = "Databases/" + migrationArea.Replace('.', '/') + "/Migrations/Initial.cs";
        var local = Compilation($$"""
            namespace Sample.Infra.Databases.{{migrationArea}}.Migrations;
            [Microsoft.EntityFrameworkCore.Infrastructure.DbContext(typeof(global::{{externalProject}}.Databases.{{externalArea}}.QAContext))]
            public class Initial : Microsoft.EntityFrameworkCore.Migrations.Migration
            {
                protected override void Up(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder builder) { }
                protected override void Down(Microsoft.EntityFrameworkCore.Migrations.MigrationBuilder builder) { }
            }
            """, "Initial.cs").WithAssemblyName("Sample.Infra").AddReferences(Framework, Utils, external.ToMetadataReference());
        local.AssertNoCompilerErrors();
        var project = new ConventionProject(true, "Sample.Infra", "Infra", "Sample.Infra", "Sample.Infra", [])
            { DomainLayout = localLayout };
        var facts = new ConventionFacts(local, project, new([PathInput("Initial.cs", localPath)], []),
            AnalyzerTestCompilation.EmptyOptionsProvider, CancellationToken.None);

        ConventionInfrastructureAnalysis.Analyze(facts);

        AssertFolder(facts, invalid);
    }

    [Fact]
    public void FeatureOwnerPrefix_Should_Return_Null_When_Local_Layout_Is_Malformed()
    {
        var domain = Compilation("namespace Sample.Domain.QA; public class OrderEntity;")
            .WithAssemblyName("Sample.Domain");
        domain.AssertNoCompilerErrors();
        var local = Compilation("namespace Sample.Infra; public class Marker;")
            .WithAssemblyName("Sample.Infra").AddReferences(domain.ToMetadataReference());
        local.AssertNoCompilerErrors();
        var project = ConventionProject.Create("Sample.Infra", "Sample.Infra", "Sample.Infra", "Invalid");
        var facts = new ConventionFacts(local, project, new([], []), AnalyzerTestCompilation.EmptyOptionsProvider, CancellationToken.None);
        var entity = local.GetTypeByMetadataName("Sample.Domain.QA.OrderEntity")!;

        facts.FeatureOwnerPrefix(null, entity).Should().BeNull();
    }

    private static ConventionFacts Facts(CSharpCompilation compilation, ImmutableArray<ConventionInput> paths)
    {
        compilation = compilation.WithAssemblyName("Sample.Infra").AddReferences(Framework, Utils);
        compilation.AssertNoCompilerErrors();
        return new(compilation, new(true, "Sample.Infra", "Infra", "Sample.Infra", compilation.AssemblyName!, []),
            new(paths, []), AnalyzerTestCompilation.EmptyOptionsProvider, CancellationToken.None);
    }

    private static ConventionInput PathInput(string source, string logical) => new("Path", source,
        ImmutableDictionary<string, string>.Empty.Add("LogicalPath", logical), Location.None);
}
