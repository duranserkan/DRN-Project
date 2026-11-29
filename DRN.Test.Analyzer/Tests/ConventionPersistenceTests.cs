using DRN.Framework.SharedKernel.Analyzers.Conventions;
using static DRN.Test.Analyzer.Tests.ClassificationTestFixture;

namespace DRN.Test.Analyzer.Tests;

public sealed class ConventionPersistenceTests
{
    private static MetadataReference FrameworkReference => AnalyzerTestCompilation.EntityFrameworkReference;
    private static MetadataReference UtilsReference => AnalyzerTestCompilation.UtilsReference;
    private static readonly string[] MissingConfigurationDiagnostics = ["DRNPERSISTENCE005"];

    private const string Imports = """
        using Microsoft.EntityFrameworkCore;
        using DRN.Framework.EntityFramework.Context;
        using DRN.Framework.EntityFramework.Attributes;
        using DRN.Framework.SharedKernel.Domain;
        using DRN.Framework.SharedKernel.Domain.Repository;
        using DRN.Framework.EntityFramework.Domain;
        using DRN.Framework.Utils.Entity;
        namespace Sample.Infra.QA;
        public class Category : AggregateRoot { public override Dto ToDto() => new(this); }

        """;

    [Fact]
    public void Drn_DbSets_Should_Expose_Only_Aggregate_Roots()
    {
        var facts = Analyze(Imports + """
            public class Child : SourceKnownEntity { public override Dto ToDto() => new(this); }
            public class Plain;
            public class DerivedCategory : Category;
            public class QAContext() : DrnContext<QAContext>(null)
            {
                public DbSet<Category> Categories => Set<Category>();
                public DbSet<DerivedCategory> Derived => Set<DerivedCategory>();
                public DbSet<Child> Children => Set<Child>();
                public DbSet<Plain> Rows => Set<Plain>();
            }
            """);
        var diagnostics = facts.Diagnostics.Where(item => item.Id == "DRNPERSISTENCE008").ToArray();
        diagnostics.Should().HaveCount(2);
        diagnostics.Select(item => item.Properties["Entity"]).Should().BeEquivalentTo(
            "Sample.Infra.QA.Child", "Sample.Infra.QA.Plain");
        diagnostics.Should().OnlyContain(item => item.Severity == DiagnosticSeverity.Warning);
        diagnostics.Select(item => item.Location.SourceTree!.GetText().ToString(item.Location.SourceSpan))
            .Should().BeEquivalentTo("Children", "Rows");
    }

    [Fact]
    public void Inherited_Generic_DbSets_Should_Be_Checked_After_Substitution()
    {
        var facts = Analyze(Imports + """
            public class Child : SourceKnownEntity { public override Dto ToDto() => new(this); }
            public abstract class ContextBase<TContext, TEntity>() : DrnContext<TContext>(null)
                where TContext : DrnContext<TContext>, new() where TEntity : class
            {
                public DbSet<TEntity> Entities => Set<TEntity>();
            }
            public class QAContext : ContextBase<QAContext, Child>;
            public class DerivedContext : QAContext;
            public class ReadContext : ContextBase<ReadContext, Category>;
            """);
        var diagnostic = facts.Diagnostics.Where(item => item.Id == "DRNPERSISTENCE008").Should().ContainSingle().Which;
        diagnostic.Properties["Entity"].Should().Be("Sample.Infra.QA.Child");
        diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan).Should().Be("Entities");
    }

    [Fact]
    public void Non_Drn_Contexts_And_Static_Or_Lookalike_Sets_Should_Not_Trigger_Aggregate_Rule()
    {
        Analyze(Imports + """
            public class Child : SourceKnownEntity { public override Dto ToDto() => new(this); }
            public class OtherContext : DbContext { public DbSet<Child> Children => Set<Child>(); }
            public class FakeSet<T>;
            public class QAContext() : DrnContext<QAContext>(null)
            {
                public static DbSet<Child> Shared => null!;
                public FakeSet<Child> Lookalike => new();
            }
            """).Diagnostics.Should().NotContain(item => item.Id == "DRNPERSISTENCE008");
    }

    [Fact]
    public void Explicit_Contradiction_Should_Report_The_Context_And_Exact_Pair()
    {
        var facts = Analyze(Imports + """
            [SourceKnownPersistence(typeof(Category))]
            [SourceKnownPersistence(typeof(Category), Inclusion = SourceKnownPersistenceInclusion.Exclude)]
            public class QAContext() : DrnContext<QAContext>(null);
            """);
        var diagnostic = facts.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("DRNPERSISTENCE004");
        diagnostic.GetMessage().Should().Contain("Category").And.Contain("QAContext");
        diagnostic.Properties["Context"].Should().Be("Sample.Infra.QA.QAContext");
        diagnostic.Properties["Entity"].Should().Be("Sample.Infra.QA.Category");
        diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan).Should().Be("QAContext");
    }

    [Fact]
    public void Multiple_Contexts_And_Attribute_Only_Mapping_Should_Not_Require_Configuration_Classes()
    {
        Analyze(Imports + """
            [SourceKnownPersistence(typeof(Category))]
            public class QAReadContext() : DrnContext<QAReadContext>(null);
            [SourceKnownPersistence(typeof(Category))]
            public class QAWriteContext() : DrnContext<QAWriteContext>(null);
            """).Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void Repository_Using_An_Excluded_Entity_Should_Report_At_The_Repository()
    {
        var facts = Analyze(Imports + """
            [SourceKnownPersistence(typeof(Category), Inclusion = SourceKnownPersistenceInclusion.Exclude)]
            public class QAContext() : DrnContext<QAContext>(null);
            public class CategoryRepository(QAContext context, IEntityUtils utils)
                : SourceKnownRepository<QAContext, Category>(context, utils);
            """);
        var diagnostic = facts.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("DRNREPOSITORY001");
        diagnostic.GetMessage().Should().Contain("explicitly excludes");
        diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan).Should().Be("CategoryRepository");
    }

    [Fact]
    public void Inherited_Closed_Repository_Should_Report_Exclusion_Without_Reporting_The_Abstract_Open_Base()
    {
        var facts = Analyze(Imports + """
            [SourceKnownPersistence(typeof(Category), Inclusion = SourceKnownPersistenceInclusion.Exclude)]
            public class QAContext() : DrnContext<QAContext>(null);
            public abstract class GenericRepository<T>(QAContext context, IEntityUtils utils)
                : SourceKnownRepository<QAContext, T>(context, utils) where T : AggregateRoot;
            public class CategoryRepository(QAContext context, IEntityUtils utils) : GenericRepository<Category>(context, utils);
            """);
        var diagnostic = facts.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("DRNREPOSITORY001");
        diagnostic.Properties["Target"].Should().Be("T:Sample.Infra.QA.CategoryRepository");
        diagnostic.Properties["Entity"].Should().Be("Sample.Infra.QA.Category");
    }

    [Fact]
    public void Navigation_Only_Owned_Keyless_And_Unmapped_Types_Should_Not_Invent_Membership_Or_Configuration_Demands()
    {
        Analyze(Imports + """
            public class UnmappedAggregate : AggregateRoot { public override Dto ToDto() => new(this); }
            [Owned] public class Details { public string Label { get; set; } = ""; }
            [Keyless] public class ReadRow { public string Label { get; set; } = ""; }
            public class Parent : AggregateRoot
            {
                public Category Category { get; set; } = null!;
                public Details Details { get; set; } = null!;
                public override Dto ToDto() => new(this);
            }
            public class QAContext() : DrnContext<QAContext>(null)
            {
                public DbSet<Parent> Parents { get; set; } = null!;
                public DbSet<ReadRow> Rows { get; set; } = null!;
            }
            """).Diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNPERSISTENCE008");
    }

    [Fact]
    public void Abstract_And_Open_Configuration_Helpers_Should_Not_Be_Treated_As_Scan_Candidates()
    {
        Analyze(Imports + """
            public class QAContext() : DrnContext<QAContext>(null);
            public abstract class AbstractConfiguration : IEntityTypeConfiguration<Category>
            {
                public abstract void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder);
            }
            public class GenericConfiguration<T> : IEntityTypeConfiguration<T> where T : class
            {
                public GenericConfiguration(int dependency) { }
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> builder) { }
            }
            """).Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void Configuration_Attribute_Should_Establish_Application_Outside_The_Default_Namespace()
    {
        var facts = Analyze("""
            using Microsoft.EntityFrameworkCore;
            using DRN.Framework.EntityFramework.Context;
            namespace Sample.Infra.QA
            {
                [EntityTypeConfiguration(typeof(Sample.Infra.Other.CategoryConfiguration))]
                public class Category : DRN.Framework.SharedKernel.Domain.AggregateRoot { public override DRN.Framework.SharedKernel.Domain.Dto ToDto() => new(this); }
                public class QAContext() : DrnContext<QAContext>(null)
                {
                    public DbSet<Category> Categories { get; set; } = null!;
                }
            }
            namespace Sample.Infra.Other
            {
                public class CategoryConfiguration : IEntityTypeConfiguration<Sample.Infra.QA.Category>
                {
                    public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Sample.Infra.QA.Category> builder) { }
                }
            }
            """, Input("Configuration", "Sample.Infra.Other.CategoryConfiguration", ("Context", "Sample.Infra.QA.QAContext")));
        facts.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("modelBuilder.Ignore<Category>();", true)]
    [DataInlineUnit("if (System.DateTime.UtcNow.Ticks > 0) modelBuilder.Ignore<Category>();", false)]
    [DataInlineUnit("Helper(modelBuilder);", false)]
    [DataInlineUnit("modelBuilder.Ignore<Category>(); modelBuilder.Entity<Category>();", false)]
    [DataInlineUnit("modelBuilder.Ignore<Category>(); Helper(modelBuilder);", false)]
    [DataInlineUnit("modelBuilder.Ignore<Category>(); modelBuilder.Entity<object>(_ => modelBuilder.Entity<Category>());", false)]
    public void Ignore_Should_Require_A_Proven_Unconditional_Ef_Call(string body, bool conflict)
    {
        var facts = Analyze(Imports + $$"""
            public class QAContext() : DrnContext<QAContext>(null)
            {
                protected override void OnModelCreating(ModelBuilder modelBuilder) { {{body}} }
                private static void Helper(ModelBuilder modelBuilder) { }
            }
            public class CategoryRepository(QAContext context, IEntityUtils utils)
                : SourceKnownRepository<QAContext, Category>(context, utils);
            """);
        facts.Diagnostics.Count(diagnostic => diagnostic.Id == "DRNREPOSITORY001").Should().Be(conflict ? 1 : 0);
    }

    [Fact]
    public void A_Hidden_Model_Method_Should_Not_Replace_The_Ef_Virtual_Configuration_Path()
    {
        Analyze(Imports + """
            public class QAContext() : DrnContext<QAContext>(null)
            {
                public new void OnModelCreating(ModelBuilder modelBuilder) { modelBuilder.Ignore<Category>(); }
            }
            public class CategoryRepository(QAContext context, IEntityUtils utils)
                : SourceKnownRepository<QAContext, Category>(context, utils);
            """).Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInline("Sample.Infra.QA.Configurations", false)]
    [DataInline("Sample.Infra.QAOther.Configurations", true)]
    public void Declared_Configuration_Should_Respect_Exact_Or_Child_Namespace(string configNamespace, bool invalid)
    {
        var source = """
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Metadata.Builders;
            using DRN.Framework.EntityFramework.Context;
            namespace Sample.Infra.QA
            {
                public class Category { public int Id { get; set; } }
                public class QAContext() : DrnContext<QAContext>(null);
            }
            """ + $$"""
            namespace {{configNamespace}}
            {
                public class CategoryConfiguration : IEntityTypeConfiguration<Sample.Infra.QA.Category>
                {
                    public void Configure(EntityTypeBuilder<Sample.Infra.QA.Category> builder) { }
                }
            }
            """;
        var configuration = configNamespace + ".CategoryConfiguration";
        var facts = Analyze(source, Input("Configuration", configuration, ("Context", "Sample.Infra.QA.QAContext")));
        facts.Diagnostics.Count(diagnostic => diagnostic.Id == "DRNPERSISTENCE005").Should().Be(invalid ? 1 : 0);
        if (invalid)
        {
            var diagnostic = facts.Diagnostics.Single();
            diagnostic.Properties["Target"].Should().Be("T:" + configuration);
            diagnostic.GetMessage().Should().Contain("CategoryConfiguration").And.Contain("QAContext");
        }
    }

    [Fact]
    public void Explicit_Configuration_Application_Should_Allow_An_External_Namespace()
    {
        var facts = Analyze(Imports + """
            public class QAContext() : DrnContext<QAContext>(null)
            {
                protected override void OnModelCreating(ModelBuilder modelBuilder)
                {
                    base.OnModelCreating(modelBuilder);
                    modelBuilder.ApplyConfiguration(new OtherConfiguration());
                }
            }
            public class OtherConfiguration : IEntityTypeConfiguration<Category>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder) { }
            }
            """, Input("Configuration", "Sample.Infra.QA.OtherConfiguration", ("Context", "Sample.Infra.QA.QAContext")));
        facts.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("Category", "", "", "Other")]
    [DataInlineUnit("Other", "", "", "Category")]
    [DataInlineUnit("Category", "model.ApplyConfiguration<Other>(new SharedConfig());", "", "")]
    [DataInlineUnit("Other", "model.ApplyConfiguration<Category>(new SharedConfig());", "", "")]
    [DataInlineUnit("Category", "model.Ignore<Other>();", "", "")]
    [DataInlineUnit("Other", "model.Ignore<Category>();", "", "")]
    [DataInlineUnit("Category", "", "Other", "")]
    [DataInlineUnit("Other", "", "Category", "")]
    [DataInlineUnit("Category", "model.Ignore<Category>();", "", "Other")]
    [DataInlineUnit("Other", "model.Ignore<Other>();", "", "Category")]
    [DataInlineUnit("Category", "Unknown(model);", "", "")]
    public void Multi_Entity_Configuration_Should_Check_Application_For_Each_Binding(
        string selectedEntity, string subsequentCall, string excludedEntity, string missingEntity)
    {
        var source = $$"""
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Metadata.Builders;
            using DRN.Framework.EntityFramework.Attributes;
            using DRN.Framework.EntityFramework.Context;
            using DRN.Framework.SharedKernel.Domain;
            using Sample.Infra.QA;
            using Sample.Infra.QA.Configurations;
            namespace Sample.Infra.QA
            {
                public class Category : AggregateRoot { public override Dto ToDto() => new(this); }
                public class Other : AggregateRoot { public override Dto ToDto() => new(this); }
            }
            namespace Sample.Infra.QA.Read
            {
                {{(excludedEntity.Length == 0 ? "" : "[SourceKnownPersistence(typeof(" + excludedEntity + "), Inclusion = SourceKnownPersistenceInclusion.Exclude)]")}}
                public class ReadContext() : DrnContext<ReadContext>(null)
                {
                    public DbSet<Category> Categories => Set<Category>();
                    public DbSet<Other> Others => Set<Other>();
                    protected override void OnModelCreating(ModelBuilder model)
                    {
                        base.OnModelCreating(model);
                        model.ApplyConfiguration<{{selectedEntity}}>(new SharedConfig());
                        {{subsequentCall}}
                    }
                    private static void Unknown(ModelBuilder model) { }
                }
            }
            namespace Sample.Infra.QA.Configurations
            {
                public class SharedConfig : IEntityTypeConfiguration<Category>, IEntityTypeConfiguration<Other>
                {
                    public void Configure(EntityTypeBuilder<Category> builder) { }
                    public void Configure(EntityTypeBuilder<Other> builder) { }
                }
            }
            """;
        var facts = Analyze(source, Input("Configuration", "Sample.Infra.QA.Configurations.SharedConfig",
            ("Context", "Sample.Infra.QA.Read.ReadContext")));
        if (missingEntity.Length == 0) facts.Diagnostics.Should().BeEmpty();
        else
        {
            var diagnostic = facts.Diagnostics.Should().ContainSingle().Which;
            diagnostic.Id.Should().Be("DRNPERSISTENCE005");
            diagnostic.Properties["Entity"].Should().Be("Sample.Infra.QA." + missingEntity);
            diagnostic.Properties["Context"].Should().Be("Sample.Infra.QA.Read.ReadContext");
        }
    }

    [Fact]
    public void Forwarded_Configure_Should_Apply_Only_The_Selected_Entity_Binding()
    {
        var facts = Analyze(Imports + """
            public class QAContext() : DrnContext<QAContext>(null);
            public class Other : AggregateRoot { public override Dto ToDto() => new(this); }
            public class ParentConfig : IEntityTypeConfiguration<Category>
            {
                void IEntityTypeConfiguration<Category>.Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder)
                    => new SharedConfig(1).Configure(builder);
            }
            public class SharedConfig(int dependency) : IEntityTypeConfiguration<Category>, IEntityTypeConfiguration<Other>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder) { }
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Other> builder) { }
            }
            """);
        facts.Diagnostics.Where(item => item.Id == "DRNPERSISTENCE005").Should().ContainSingle()
            .Which.Properties["Entity"].Should().Be("Sample.Infra.QA.Other");
    }

    [Theory]
    [DataInlineUnit("base.OnModelCreating(model); model.Entity<Category>();", true)]
    [DataInlineUnit("model.Entity<Category>(); base.OnModelCreating(model);", false)]
    [DataInlineUnit("base.OnModelCreating(model); base.OnModelCreating(model);", false)]
    [DataInlineUnit("base.OnModelCreating(new ModelBuilder());", false)]
    [DataInlineUnit("if (System.DateTime.UtcNow.Ticks > 0) base.OnModelCreating(model);", false)]
    [DataInlineUnit("base.OnModelCreating(model); Helper(model);", false)]
    [DataInlineUnit("base.OnModelCreating(model); new ModelBuilder().Entity<Category>();", false)]
    [DataInlineUnit("base.OnModelCreating(model); model.Ignore(typeof(Category));", false)]
    [DataInlineUnit("base.OnModelCreating(model); model.Entity<Category>(builder => new CategoryConfig(1).Configure(builder));", false)]
    public void Default_Scan_Proof_Should_Require_Supported_Calls_On_The_Original_Builder(string body, bool missing)
    {
        var facts = Analyze(Imports + $$"""
            public class QAContext() : DrnContext<QAContext>(null)
            {
                protected override void OnModelCreating(ModelBuilder model) { {{body}} }
                private static void Helper(ModelBuilder model) { }
            }
            public class CategoryConfig(int dependency) : IEntityTypeConfiguration<Category>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder) { }
            }
            """);
        facts.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal(
            missing ? MissingConfigurationDiagnostics : Array.Empty<string>());
    }

    [Theory]
    [DataInline("private CategoryConfiguration() { }", false)]
    [DataInline("public CategoryConfiguration(int dependency) { }", true)]
    public void Configuration_Scan_Should_Require_A_Parameterless_Constructor_Without_Rejecting_Private_Ones(string constructor, bool invalid)
    {
        var facts = Analyze(Imports + $$"""
            public class QAContext() : DrnContext<QAContext>(null);
            public class CategoryConfiguration : IEntityTypeConfiguration<Category>
            {
                {{constructor}}
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder) { }
            }
            """, Input("Configuration", "Sample.Infra.QA.CategoryConfiguration", ("Context", "Sample.Infra.QA.QAContext")));
        facts.Diagnostics.Count(diagnostic => diagnostic.Id == "DRNPERSISTENCE005").Should().Be(invalid ? 1 : 0);
    }

    [Theory]
    [DataInline("private CategoryConfiguration() { }", false)]
    [DataInline("public CategoryConfiguration(int dependency) { }", true)]
    public void Ordinary_Configuration_Should_Be_Checked_Without_An_Explicit_Association(string constructor, bool invalid)
    {
        var facts = Analyze(Imports + $$"""
            public class QAContext() : DrnContext<QAContext>(null);
            public class CategoryConfiguration : IEntityTypeConfiguration<Category>
            {
                {{constructor}}
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder) { }
            }
            """);
        facts.Diagnostics.Count(diagnostic => diagnostic.Id == "DRNPERSISTENCE005").Should().Be(invalid ? 1 : 0);
        if (invalid) facts.Diagnostics.Single().Properties["Context"].Should().Be("Sample.Infra.QA.QAContext");
    }

    [Theory]
    [DataInlineUnit("base.OnModelCreating(model);", true)]
    [DataInlineUnit("model.Ignore<Category>();", false)]
    public void Shared_Model_Override_Chains_Should_Preserve_Default_Scan_Behavior(string body, bool defaultScan)
    {
        var facts = Analyze(Imports + $$"""
            public class QAContext() : DrnContext<QAContext>(null)
            {
                protected override void OnModelCreating(ModelBuilder model) { {{body}} }
            }
            public class FirstContext : QAContext
            {
                protected override void OnModelCreating(ModelBuilder model) => base.OnModelCreating(model);
            }
            public class SecondContext : QAContext
            {
                protected override void OnModelCreating(ModelBuilder model) => base.OnModelCreating(model);
            }
            """);
        foreach (var name in new[] { "QAContext", "FirstContext", "SecondContext" })
        {
            var context = facts.Compilation.GetTypeByMetadataName("Sample.Infra.QA." + name)!;
            ConventionPersistenceAnalysis.GetModel(facts, context).DefaultScan.Should().Be(defaultScan);
        }
    }

    [Theory]
    [DataInlineUnit("model.ApplyConfiguration(new CategoryConfiguration(1));", "=> base.OnModelCreating(model);", false)]
    [DataInlineUnit("model.ApplyConfiguration(new CategoryConfiguration(1));", "{ base.OnModelCreating(model); model.Entity<Category>(); }", false)]
    [DataInlineUnit("model.Ignore<Category>();", "=> base.OnModelCreating(model);", false)]
    [DataInlineUnit("model.Ignore<Category>();", "{ base.OnModelCreating(model); model.Entity<Category>(); }", true)]
    [DataInlineUnit("", "=> base.OnModelCreating(model);", true)]
    [DataInlineUnit("", "{ base.OnModelCreating(model); model.ApplyConfiguration(new CategoryConfiguration(1)); }", false)]
    public void Forwarded_Model_Overrides_Should_Preserve_Base_Evidence_And_Apply_Child_Changes(
        string baseSetup, string derivedOverride, bool missing)
    {
        var facts = Analyze(Imports + $$"""
            public class QAContext() : DrnContext<QAContext>(null)
            {
                protected override void OnModelCreating(ModelBuilder model)
                {
                    base.OnModelCreating(model);
                    {{baseSetup}}
                }
            }
            public class MiddleContext : QAContext
            {
                protected override void OnModelCreating(ModelBuilder model) => base.OnModelCreating(model);
            }
            public class ReadContext : MiddleContext
            {
                protected override void OnModelCreating(ModelBuilder model) {{derivedOverride}}
            }
            public class CategoryConfiguration(int dependency) : IEntityTypeConfiguration<Category>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder) { }
            }
            """, Input("Configuration", "Sample.Infra.QA.CategoryConfiguration", ("Context", "Sample.Infra.QA.ReadContext")));
        var context = facts.Compilation.GetTypeByMetadataName("Sample.Infra.QA.ReadContext")!;
        ConventionPersistenceAnalysis.GetModel(facts, context).DefaultScan.Should().BeTrue();
        if (missing)
        {
            var diagnostic = facts.Diagnostics.Should().ContainSingle().Which;
            diagnostic.Id.Should().Be("DRNPERSISTENCE005");
            diagnostic.Properties["Entity"].Should().Be("Sample.Infra.QA.Category");
            diagnostic.Properties["Context"].Should().Be("Sample.Infra.QA.ReadContext");
        }
        else facts.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("DbSet", "")]
    [DataInlineUnit("Membership", "")]
    [DataInlineUnit("Repository", "")]
    [DataInlineUnit("DbSet", "protected override void OnModelCreating(ModelBuilder model) { base.OnModelCreating(model); }")]
    [DataInlineUnit("DbSet", "protected override void OnModelCreating(ModelBuilder model) => base.OnModelCreating(model);")]
    public void Unique_Positive_Membership_Should_Associate_An_Ordinary_Configuration_In_A_Sibling_Area(string evidence, string modelOverride)
    {
        var membership = evidence == "Membership" ? "[SourceKnownPersistence(typeof(Category))]" : "";
        var dbSet = evidence == "DbSet" ? "public DbSet<Category> Categories => Set<Category>();" : "";
        var repository = evidence == "Repository"
            ? "public class CategoryRepository(WriteContext context, IEntityUtils utils) : SourceKnownRepository<WriteContext, Category>(context, utils);" : "";
        var facts = Analyze($$"""
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Metadata.Builders;
            using DRN.Framework.EntityFramework.Attributes;
            using DRN.Framework.EntityFramework.Context;
            using DRN.Framework.EntityFramework.Domain;
            using DRN.Framework.SharedKernel.Domain;
            using DRN.Framework.Utils.Entity;
            namespace Sample.Infra.QA
            {
                public class Category : AggregateRoot { public override Dto ToDto() => new(this); }
            }
            namespace Sample.Infra.QA.Write
            {
                {{membership}}
                public class WriteContext() : DrnContext<WriteContext>(null) { {{dbSet}} {{modelOverride}} }
                {{repository}}
            }
            namespace Sample.Infra.QA.Configurations
            {
                public class CategoryConfiguration : IEntityTypeConfiguration<Category>
                {
                    public void Configure(EntityTypeBuilder<Category> builder) { }
                }
            }
            """);
        facts.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNPERSISTENCE005");
        facts.Diagnostics.Single().Properties["Context"].Should().Be("Sample.Infra.QA.Write.WriteContext");
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public void Cqrs_Configuration_Association_Should_Stay_In_The_Nearest_Context_Area(bool invalidReadConfiguration)
    {
        var constructor = invalidReadConfiguration ? "public ReadConfiguration(int dependency) { }" : "";
        var facts = Analyze($$"""
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Metadata.Builders;
            using DRN.Framework.EntityFramework.Context;
            namespace Sample.Infra.QA { public class Category : DRN.Framework.SharedKernel.Domain.AggregateRoot { public override DRN.Framework.SharedKernel.Domain.Dto ToDto() => new(this); } }
            namespace Sample.Infra.QA.Read
            {
                public class ReadContext() : DrnContext<ReadContext>(null)
                {
                    public DbSet<Category> Categories => Set<Category>();
                }
            }
            namespace Sample.Infra.QA.Read.Configurations
            {
                public class ReadConfiguration : IEntityTypeConfiguration<Category>
                {
                    {{constructor}}
                    public void Configure(EntityTypeBuilder<Category> builder) { }
                }
            }
            namespace Sample.Infra.QA.Write
            {
                public class WriteContext() : DrnContext<WriteContext>(null)
                {
                    public DbSet<Category> Categories => Set<Category>();
                }
            }
            namespace Sample.Infra.QA.Write.Configurations
            {
                public class WriteConfiguration : IEntityTypeConfiguration<Category>
                {
                    public void Configure(EntityTypeBuilder<Category> builder) { }
                }
            }
            namespace Sample.Infra.QA.Configurations
            {
                public class SharedConfiguration : IEntityTypeConfiguration<Category>
                {
                    public void Configure(EntityTypeBuilder<Category> builder) { }
                }
            }
            """);
        facts.Diagnostics.Should().HaveCount(invalidReadConfiguration ? 1 : 0);
        if (invalidReadConfiguration)
        {
            var diagnostic = facts.Diagnostics.Single();
            diagnostic.Id.Should().Be("DRNPERSISTENCE005");
            diagnostic.Properties["Context"].Should().Be("Sample.Infra.QA.Read.ReadContext");
        }
    }

    [Fact]
    public void Unrelated_Construction_Should_Not_Waive_A_Default_Discovery_Failure()
    {
        var facts = Analyze(Imports + """
            public class QAContext() : DrnContext<QAContext>(null)
            {
                public HelperConfiguration Factory() => new HelperConfiguration(32);
            }
            public class Factory
            {
                public object Make() => new HelperConfiguration(32);
            }
            public class HelperConfiguration(int length) : IEntityTypeConfiguration<Category>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder) { }
            }
            """);
        facts.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNPERSISTENCE005");
    }

    [Theory]
    [DataInline("public void Unused(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder) => new HelperConfiguration(32).Configure(builder);")]
    [DataInline("public object Unused() => new HelperConfiguration(32);")]
    public void Unrelated_Composite_Member_Should_Not_Claim_Application(string member)
    {
        var facts = Analyze(Imports + $$"""
            public class QAContext() : DrnContext<QAContext>(null);
            public class CategoryConfiguration : IEntityTypeConfiguration<Category>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder) { }
                {{member}}
            }
            public class HelperConfiguration(int length) : IEntityTypeConfiguration<Category>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder) { }
            }
            """);
        facts.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNPERSISTENCE005");
    }

    [Fact]
    public void Conditional_Composite_Configuration_Should_Remain_Possible_Application()
    {
        Analyze(Imports + """
            public class QAContext() : DrnContext<QAContext>(null);
            public class CategoryConfiguration : IEntityTypeConfiguration<Category>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder)
                {
                    if (System.Environment.GetEnvironmentVariable("APPLY_HELPER") == "true")
                        new HelperConfiguration(32).Configure(builder);
                }
            }
            public class HelperConfiguration(int length) : IEntityTypeConfiguration<Category>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder) { }
            }
            """).Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInline("System.Action deferred = () => new HelperConfiguration(32).Configure(builder);")]
    [DataInline("void Deferred() => new HelperConfiguration(32).Configure(builder);")]
    public void Uninvoked_Nested_Configure_Delegation_Should_Not_Waive_Discovery(string nested)
    {
        var facts = Analyze(Imports + $$"""
            public class QAContext() : DrnContext<QAContext>(null);
            public class CategoryConfiguration : IEntityTypeConfiguration<Category>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder)
                {
                    {{nested}}
                }
            }
            public class HelperConfiguration(int length) : IEntityTypeConfiguration<Category>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder) { }
            }
            """);
        facts.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNPERSISTENCE005");
    }

    [Fact]
    public void A_Discoverable_Composite_Configuration_Should_Allow_A_Parameterized_Helper()
    {
        Analyze(Imports + """
            public class QAContext() : DrnContext<QAContext>(null);
            public class CategoryConfiguration : IEntityTypeConfiguration<Category>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder)
                    => new HelperConfiguration(32).Configure(builder);
            }
            public class HelperConfiguration(int length) : IEntityTypeConfiguration<Category>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder) { }
            }
            """).Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInline("ConfigureCore(builder);", false)]
    [DataInline("Forward(builder);", false)]
    [DataInline("void Apply(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> value) => ConfigureCore(value); Apply(builder);", false)]
    [DataInline("", true)]
    [DataInline("Cycle(builder);", false)]
    public void Helper_Delegation_Should_Require_A_Forwarding_Path_From_Configure(string body, bool warning)
    {
        var facts = Analyze(Imports + $$"""
            public class QAContext() : DrnContext<QAContext>(null);
            public class CategoryConfiguration : IEntityTypeConfiguration<Category>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder)
                {
                    {{body}}
                }
                private void Forward(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder)
                    => ConfigureCore(builder);
                private void ConfigureCore(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder)
                    => new HelperConfiguration(32).Configure(builder);
                private void Cycle(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder)
                {
                    if (System.Environment.GetEnvironmentVariable("APPLY_HELPER") == "true")
                        ConfigureCore(builder);
                    Cycle(builder);
                }
            }
            public class HelperConfiguration(int length) : IEntityTypeConfiguration<Category>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder) { }
            }
            """);
        facts.Diagnostics.Should().HaveCount(warning ? 1 : 0);
        if (warning) facts.Diagnostics.Single().Id.Should().Be("DRNPERSISTENCE005");
    }

    [Fact]
    public void Composition_In_One_Context_Area_Should_Not_Waive_An_Explicit_Association_To_Another()
    {
        var facts = Analyze("""
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Metadata.Builders;
            using DRN.Framework.EntityFramework.Context;
            namespace Sample.Infra.QA { public class Category { public int Id { get; set; } } }
            namespace Sample.Infra.QA.Read
            {
                public class ReadContext() : DrnContext<ReadContext>(null);
            }
            namespace Sample.Infra.QA.Read.Configurations
            {
                public class ReadConfiguration : IEntityTypeConfiguration<Category>
                {
                    public void Configure(EntityTypeBuilder<Category> builder)
                        => new HelperConfiguration(32).Configure(builder);
                }
                public class HelperConfiguration(int length) : IEntityTypeConfiguration<Category>
                {
                    public void Configure(EntityTypeBuilder<Category> builder) { }
                }
            }
            namespace Sample.Infra.QA.Write
            {
                public class WriteContext() : DrnContext<WriteContext>(null);
            }
            """, Input("Configuration", "Sample.Infra.QA.Read.Configurations.HelperConfiguration",
            ("Context", "Sample.Infra.QA.Write.WriteContext")));
        facts.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNPERSISTENCE005");
        facts.Diagnostics.Single().Properties["Context"].Should().Be("Sample.Infra.QA.Write.WriteContext");
    }

    [Theory]
    [DataInline("QA/Migrations", false)]
    [DataInline("Other/Migrations", true)]
    public void Migration_And_Designer_Partials_Should_Report_One_Context_Association(string destination, bool conflict)
    {
        var facts = Analyze("""
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Infrastructure;
            using Microsoft.EntityFrameworkCore.Migrations;
            using DRN.Framework.EntityFramework.Context;
            namespace Sample.Infra.QA
            {
                public class QAContext() : DrnContext<QAContext>(null);
            }
            namespace Sample.Infra.QA.Migrations
            {
                public partial class Initial : Migration
                {
                    protected override void Up(MigrationBuilder migrationBuilder) { }
                    protected override void Down(MigrationBuilder migrationBuilder) { }
                }
                [DbContext(typeof(Sample.Infra.QA.QAContext))]
                [Migration("20260101000000_Initial")]
                public partial class Initial
                {
                    protected override void BuildTargetModel(ModelBuilder modelBuilder) { }
                }
            }
            """, Input("Context", "Sample.Infra.QA.QAContext", ("Migrations", destination)));
        facts.Diagnostics.Count(diagnostic => diagnostic.Id == "DRNPERSISTENCE006").Should().Be(conflict ? 1 : 0);
        if (conflict) facts.Diagnostics.Single().Properties["Target"].Should().Be("T:Sample.Infra.QA.Migrations.Initial");
    }

    [Theory]
    [DataInline("QA/Migrations", false)]
    [DataInline("Other/Migrations", true)]
    public void Snapshot_Metadata_Should_Be_Checked_Even_When_Generated(string destination, bool conflict)
    {
        var source = """
            // <auto-generated />
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Infrastructure;
            using DRN.Framework.EntityFramework.Context;
            namespace Sample.Infra.QA
            {
                public class QAContext() : DrnContext<QAContext>(null);
            }
            namespace Sample.Infra.QA.Migrations
            {
                [DbContext(typeof(Sample.Infra.QA.QAContext))]
                public class QASnapshot : ModelSnapshot
                {
                    protected override void BuildModel(ModelBuilder modelBuilder) { }
                }
            }
            """;
        var facts = Analyze(source, Input("Context", "Sample.Infra.QA.QAContext", ("Migrations", destination)));
        facts.Diagnostics.Count(diagnostic => diagnostic.Id == "DRNPERSISTENCE006").Should().Be(conflict ? 1 : 0);
        if (conflict)
        {
            facts.Diagnostics.Single().Location.Kind.Should().Be(LocationKind.ExternalFile);
            facts.Diagnostics.Single().AdditionalLocations.Should().NotBeEmpty();
        }
    }

    [Theory]
    [DataInline("Shop.Persistence.Sales.Migrations", "Infra/Sales/Migrations/Snapshot.cs", false)]
    [DataInline("Shop.Persistence.Sales.Migrations.Archive", "Infra/Sales/Migrations/Snapshot.cs", true)]
    [DataInline("Shop.Persistence.Sales.Migrations", "Infra/Sales/Migrations/Archive/Snapshot.cs", true)]
    [DataInline("Shop.Persistence.Infra.Sales.Migrations", "Infra/Sales/Migrations/Snapshot.cs", true)]
    [DataInline("Shop.Persistence.Sales.Migrations", "Sales/Migrations/Snapshot.cs", true)]
    public void Split_Role_Migration_Namespace_Should_Exclude_Only_The_Logical_Role_Prefix(string snapshotNamespace, string logicalPath, bool conflict)
    {
        var facts = Analyze($$"""
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Infrastructure;
            using DRN.Framework.EntityFramework.Context;
            namespace Shop.Persistence.Sales
            {
                public class SalesContext() : DrnContext<SalesContext>(null);
            }
            namespace {{snapshotNamespace}}
            {
                [DbContext(typeof(Shop.Persistence.Sales.SalesContext))]
                public class SalesSnapshot : ModelSnapshot
                {
                    protected override void BuildModel(ModelBuilder modelBuilder) { }
                }
            }
            """,
            Input("Role", "Infra", ("NamespacePrefix", "Shop.Persistence"), ("LogicalPathPrefix", "Infra")),
            Input("Context", "Shop.Persistence.Sales.SalesContext", ("Migrations", "Infra/Sales/Migrations")),
            Input("Path", "Models.cs", ("LogicalPath", logicalPath)));
        facts.Diagnostics.Count(diagnostic => diagnostic.Id == "DRNPERSISTENCE006").Should().Be(conflict ? 1 : 0);
        if (conflict)
            facts.Diagnostics.Single().GetMessage().Should().Contain("Infra/Sales/Migrations");
    }

    [Fact]
    public void Semantic_Lookalikes_Should_Not_Be_Repositories_Configurations_Or_Snapshots()
    {
        Analyze("""
            namespace Sample.Infra.QA;
            public class Repository;
            public class Snapshot;
            public interface IEntityTypeConfiguration<T>;
            public class Configuration : IEntityTypeConfiguration<Repository>;
            """).Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInline(false, false)]
    [DataInline(false, true)]
    [DataInline(true, false)]
    [DataInline(true, true)]
    public async Task Separate_Migration_Assembly_Should_Use_Its_Own_Namespace_And_Exact_Declared_Assembly(bool emitted, bool wrongAssembly)
    {
        var framework = FrameworkReference;
        var utils = UtilsReference;
        var producer = Compilation("""
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.ProjectName", "Sample.Infra")]
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.RootNamespace", "Sample.Infra")]
            namespace Sample.Infra.Databases.QA;
            public class QAContext : DRN.Framework.EntityFramework.Context.DrnContext<QAContext>
            {
                public QAContext() : base(null) { }
                public QAContext(Microsoft.EntityFrameworkCore.DbContextOptions<QAContext> options) : base(options) { }
            }
            """).WithAssemblyName("Sample.Persistence").AddReferences(framework, utils);
        producer.AssertNoCompilerErrors();
        MetadataReference reference = emitted
            ? AnalyzerTestCompilation.EmitReference(producer, options: AnalyzerTestCompilation.ReferenceAssemblyOptions)
            : producer.ToMetadataReference();
        var consumer = Compilation("""
            // <auto-generated />
            namespace Migrations.Infra.Databases.QA.Migrations;
            [Microsoft.EntityFrameworkCore.Infrastructure.DbContext(typeof(Sample.Infra.Databases.QA.QAContext))]
            public class QASnapshot : Microsoft.EntityFrameworkCore.Infrastructure.ModelSnapshot
            {
                protected override void BuildModel(Microsoft.EntityFrameworkCore.ModelBuilder builder) { }
            }
            """, "QASnapshot.cs").WithAssemblyName("Sample.Migrations").AddReferences(framework, utils, reference)
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
                using Microsoft.Extensions.DependencyInjection;
                using DRN.Framework.Utils.DependencyInjection;
                namespace Migrations.Infra;
                public static class MigrationsModule
                {
                    public static IServiceCollection AddMigrationsServices(this IServiceCollection services)
                    {
                        services.AddServicesWithAttributes();
                        return services;
                    }
                }
                """, path: "MigrationsModule.cs"));
        consumer.AssertNoCompilerErrors();
        var expectedAssembly = wrongAssembly ? "Sample.OtherMigrations" : "Sample.Migrations";
        var fixture = ConventionTestDependencies.WithRequiredLayers(consumer, "Infra");
        var input = new ProjectDiagnosticRulesTests.RuleFile(ConventionInputs.FileName, $$"""
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Reference("Inventory", Stage = "Complete")]
            [assembly: DRN.Conventions.Path("QASnapshot.cs", LogicalPath = "Databases/QA/Migrations/QASnapshot.cs")]
            [assembly: DRN.Conventions.Context("Sample.Infra.Databases.QA.QAContext", Migrations = "Databases/QA/Migrations", MigrationsAssembly = "{{expectedAssembly}}")]
            """ + "\n" + ConventionTestDependencies.Serialize(fixture.Records));
        var diagnostics = await AnalyzerTestCompilation.Analyze(fixture.Compilation, new SourceKnownConventionAnalyzer(),
            AnalyzerTestCompilation.ConventionOptions("Migrations.Infra", files: input));
        diagnostics.Should().HaveCount(wrongAssembly ? 1 : 0);
        if (!wrongAssembly) return;
        var diagnostic = diagnostics.Single();
        diagnostic.Id.Should().Be("DRNPERSISTENCE006");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Warning);
        diagnostic.GetMessage().Should().Be("Migration artifact 'QASnapshot' identifies context 'QAContext' inconsistently with declared destination 'Sample.OtherMigrations:Databases/QA/Migrations'.");
        diagnostic.Location.Kind.Should().Be(LocationKind.ExternalFile);
        diagnostic.Properties["Context"].Should().Be("Sample.Infra.Databases.QA.QAContext");
        var snapshotTree = consumer.SyntaxTrees.Single(tree => tree.FilePath == "QASnapshot.cs");
        diagnostic.AdditionalLocations.Should().OnlyContain(location => location.SourceTree == snapshotTree);
    }

    [Theory]
    [DataInline("Category", false)]
    [DataInline("Other", true)]
    public void Explicit_Service_Repository_Binding_Should_Use_The_Contract_Entity(string repositoryEntity, bool conflict)
    {
        var facts = AnalyzeRole("""
            using DRN.Framework.SharedKernel.Domain;
            using DRN.Framework.SharedKernel.Domain.Repository;
            namespace Sample.Application.QA;
            public class Category : AggregateRoot { public override Dto ToDto() => new(this); }
            public class Other : AggregateRoot { public override Dto ToDto() => new(this); }
            """ + $$"""
            public class CategoryService(ISourceKnownRepository<{{repositoryEntity}}> repository) : ISourceKnownService<Category>
            {
                public ISourceKnownRepository<Category> Repository => (ISourceKnownRepository<Category>)repository;
            }
            """, "Application");
        facts.Diagnostics.Count(diagnostic => diagnostic.Id == "DRNREPOSITORY002").Should().Be(conflict ? 1 : 0);
        if (conflict)
            facts.Diagnostics.Single().Location.SourceTree!.GetText().ToString(facts.Diagnostics.Single().Location.SourceSpan)
                .Should().Be("Repository");
    }

    [Fact]
    public void Explicit_Multi_Aggregate_Adapter_Should_Preserve_The_Selected_Service_Repository_Binding()
    {
        var facts = AnalyzeRole("""
            using DRN.Framework.SharedKernel.Domain;
            using DRN.Framework.SharedKernel.Domain.Repository;
            namespace Sample.Application.QA;
            public class Category : AggregateRoot { public override Dto ToDto() => new(this); }
            public class Other : AggregateRoot { public override Dto ToDto() => new(this); }
            public interface IAdapter : ISourceKnownRepository<Category>, ISourceKnownRepository<Other>;
            public class CategoryService(IAdapter repository) : ISourceKnownService<Category>
            {
                public ISourceKnownRepository<Category> Repository => repository;
            }
            """, "Application");
        facts.Diagnostics.Should().BeEmpty();
    }

    private static ConventionInput Input(string kind, string identity, params (string Key, string Value)[] fields) =>
        new(kind, identity, fields.ToImmutableDictionary(field => field.Key, field => field.Value),
            Location.Create("DrnConventionInputs.g.cs", new(0, 1), new(new(0, 0), new(0, 1))));

    private static ConventionFacts Analyze(string source, params ConventionInput[] records) => AnalyzeRole(source, "Infra", records);

    private static ConventionFacts AnalyzeRole(string source, string role, params ConventionInput[] records)
    {
        var compilation = Compilation(source).WithAssemblyName("Sample." + role)
            .AddReferences(FrameworkReference, UtilsReference);
        compilation.AssertNoCompilerErrors();
        var options = AnalyzerTestCompilation.ConventionOptionsProvider("Sample." + role);
        var project = ConventionProject.Read(compilation, options.GlobalOptions);
        var facts = new ConventionFacts(compilation, project, new([.. records], []), options, CancellationToken.None);
        ConventionPersistenceAnalysis.Analyze(facts);
        return facts;
    }
}
