using DRN.Framework.SharedKernel.Analyzers.Conventions;
using static DRN.Test.Analyzer.Tests.ClassificationTestFixture;

namespace DRN.Test.Analyzer.Tests;

public sealed class ConventionContextTests
{
    private static MetadataReference FrameworkReference => AnalyzerTestCompilation.EntityFrameworkReference;
    private static MetadataReference UtilsReference => AnalyzerTestCompilation.UtilsReference;

    [Fact]
    public void Concrete_Ef_Contexts_Should_Require_IDrnContext_Without_Diagnosing_Abstract_Bases()
    {
        var facts = Facts("""
            namespace Sample.Infra.Databases.QA;
            public abstract class ExternalBaseContext : Microsoft.EntityFrameworkCore.DbContext;
            public class QAContext : ExternalBaseContext;
            public class GenericContext<T> : ExternalBaseContext;
            public class LookalikeContext;
            """);
        ConventionContextAnalysis.Analyze(facts);
        var diagnostics = facts.Diagnostics.Where(item => item.Id == "DRNPERSISTENCE007").ToArray();
        diagnostics.Should().HaveCount(2);
        diagnostics.Select(item => item.Properties["Target"]).Should().BeEquivalentTo(
            "T:Sample.Infra.Databases.QA.QAContext", "T:Sample.Infra.Databases.QA.GenericContext`1");
        diagnostics.Should().OnlyContain(item => item.Severity == DiagnosticSeverity.Warning);
    }

    [Fact]
    public void Direct_And_Inherited_Context_Interfaces_Should_Satisfy_Policy_Without_A_Drn_Base()
    {
        var facts = Facts("""
            namespace Sample.Infra.Databases.QA;
            public class QAContext : Microsoft.EntityFrameworkCore.DbContext, DRN.Framework.EntityFramework.Context.IDrnContext
            {
                public Microsoft.EntityFrameworkCore.DbSet<T> GetEntities<T>() where T : DRN.Framework.SharedKernel.Domain.SourceKnownEntity => Set<T>();
                public void ConfigureDesignTimeServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
            }
            public class ReadContext : QAContext;
            """);
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().NotContain(item => item.Id == "DRNPERSISTENCE007" || item.Id == "DRNPERSISTENCE001");
    }

    [Fact]
    public void Context_Metadata_Should_Recognize_A_Noncompliant_Ef_Context_And_Report_The_Policy()
    {
        var facts = Facts("namespace Sample.Infra.Databases.QA; public class QAContext : Microsoft.EntityFrameworkCore.DbContext;",
            new ConventionInput("Context", "Sample.Infra.Databases.QA.QAContext", ImmutableDictionary<string, string>.Empty
                .Add("Repositories", "Databases/QA/Repositories").Add("Migrations", "Databases/QA/Migrations"), Location.None));
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNPERSISTENCE007");
    }

    [Theory]
    [DataInline("QAContext", false)]
    [DataInline("QADbContext", false)]
    [DataInline("QAReadContext", false)]
    [DataInline("QAReadDbContext", false)]
    [DataInline("QAWriteContext", false)]
    [DataInline("Context", true)]
    [DataInline("QAStore", true)]
    public void Context_Names_Should_Require_A_Nonempty_Stem_Without_Limiting_Cqrs(string name, bool warning)
    {
        var facts = Facts(ContextSource(name));
        ConventionContextAnalysis.Analyze(facts);
        var diagnostics = facts.Diagnostics.Where(item => item.Id == "DRNSTRUCTURE002").ToArray();
        diagnostics.Should().HaveCount(warning ? 1 : 0);
        if (!warning) return;
        diagnostics[0].GetMessage().Should().Contain(name);
        diagnostics[0].Location.SourceTree!.GetText().ToString(diagnostics[0].Location.SourceSpan).Should().Be(name);
    }

    [Fact]
    public void Context_Lookalikes_And_Open_Abstract_Intermediates_Should_Not_Be_Diagnosed()
    {
        var facts = Facts("""
            namespace Sample.Infra.Databases.QA;
            public class Store;
            public abstract class BaseStore<T> : DRN.Framework.EntityFramework.Context.DrnContext<T>
                where T : BaseStore<T>, new()
            {
                protected BaseStore(Microsoft.EntityFrameworkCore.DbContextOptions<T> options) : base(options) { }
            }
            """);
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void Context_Owner_Overrides_Cannot_Resolve_A_Naming_Mismatch()
    {
        var source = ContextSource("QAReadContext") + ContextSource("QAWriteContext").Replace("namespace Sample.Infra.Databases.QA;", "");
        var unmapped = Facts(source);
        ConventionContextAnalysis.Analyze(unmapped);
        unmapped.Diagnostics.Count(item => item.Id == "DRNCONVENTIONINPUT001" && item.GetMessage().Contains("inconsistent with subdomain")).Should().Be(2);
        var fields = ImmutableDictionary<string, string>.Empty.Add("Subdomain", "QA").Add("Reason", "Separate CQRS context in QA.");
        var mapped = Facts(source, new ConventionInput("Context", "Sample.Infra.Databases.QA.QAReadContext", fields, Location.None),
            new ConventionInput("Context", "Sample.Infra.Databases.QA.QAWriteContext", fields, Location.None));
        ConventionContextAnalysis.Analyze(mapped);
        mapped.Diagnostics.Should().Contain(item => item.Id == "DRNCONVENTIONINPUT001");
    }

    [Theory]
    [DataInlineUnit(false, "Test", "TestContext", "")]
    [DataInlineUnit(false, "Test", "TestDbContext", "")]
    [DataInlineUnit(false, "Test", "SampleTestContext",
        "Convention input 'SampleTestContext:Subdomain' is inconsistent with subdomain 'Test'. Use subdomain 'Test' with context 'TestContext' or 'TestDbContext', or subdomain 'SampleTest' with context 'SampleTestContext'. Align the namespace and folder.")]
    [DataInlineUnit(false, "Test", "SampleTestDbContext",
        "Convention input 'SampleTestDbContext:Subdomain' is inconsistent with subdomain 'Test'. Use subdomain 'Test' with context 'TestContext' or 'TestDbContext', or subdomain 'SampleTest' with context 'SampleTestDbContext'. Align the namespace and folder.")]
    [DataInlineUnit(false, "Test", "TestDbDbContext",
        "Convention input 'TestDbDbContext:Subdomain' is inconsistent with subdomain 'Test'. Use subdomain 'Test' with context 'TestContext' or 'TestDbContext', or subdomain 'TestDb' with context 'TestDbDbContext'. Align the namespace and folder.")]
    [DataInlineUnit(false, "Test", "TestDBContext",
        "Convention input 'TestDBContext:Subdomain' is inconsistent with subdomain 'Test'. Use subdomain 'Test' with context 'TestContext' or 'TestDbContext', or subdomain 'TestDB' with context 'TestDBContext'. Align the namespace and folder.")]
    [DataInlineUnit(false, "Test", "DbContext",
        "Convention input 'DbContext:Subdomain' is inconsistent with subdomain 'Test'. Use subdomain 'Test' with context 'TestContext' or 'TestDbContext', or subdomain 'Db' with context 'DbContext'. Align the namespace and folder.")]
    [DataInlineUnit(false, "TestDb", "TestDbContext", "")]
    [DataInlineUnit(false, "TestDb", "TestDbDbContext", "")]
    [DataInlineUnit(false, "TestDb", "TestContext",
        "Convention input 'TestContext:Subdomain' is inconsistent with subdomain 'TestDb'. Use subdomain 'TestDb' with context 'TestDbContext' or 'TestDbDbContext', or subdomain 'Test' with context 'TestContext'. Align the namespace and folder.")]
    [DataInlineUnit(true, "Billing.Sales", "SalesContext", "")]
    [DataInlineUnit(true, "Billing.Sales", "SalesDbContext", "")]
    [DataInlineUnit(true, "Billing.Sales", "BillingSalesContext", "")]
    [DataInlineUnit(true, "Billing.Sales", "BillingSalesDbContext", "")]
    [DataInlineUnit(true, "Billing.Db", "BillingDbContext", "")]
    [DataInlineUnit(true, "Billing.Db", "BillingDbDbContext", "")]
    [DataInlineUnit(true, "Billing.Sales", "BillingContext",
        "Convention input 'BillingContext:Subdomain' is inconsistent with subdomain 'Billing/Sales'. Use subdomain 'Billing/Sales' with context 'SalesContext', 'SalesDbContext', 'BillingSalesContext', or 'BillingSalesDbContext', or subdomain 'Billing' with context 'BillingContext'. Align the namespace and folder.")]
    [DataInlineUnit(true, "Billing.Sales", "BillingDbContext",
        "Convention input 'BillingDbContext:Subdomain' is inconsistent with subdomain 'Billing/Sales'. Use subdomain 'Billing/Sales' with context 'SalesContext', 'SalesDbContext', 'BillingSalesContext', or 'BillingSalesDbContext', or subdomain 'Billing' with context 'BillingDbContext'. Align the namespace and folder.")]
    [DataInlineUnit(true, "Billing.Sales", "SalesReadDbContext",
        "Convention input 'SalesReadDbContext:Subdomain' is inconsistent with subdomain 'Billing/Sales'. Use subdomain 'Billing/Sales' with context 'SalesContext', 'SalesDbContext', 'BillingSalesContext', or 'BillingSalesDbContext', or subdomain 'SalesRead' with context 'SalesReadDbContext'. Align the namespace and folder.")]
    public void Conventional_Context_Names_Should_Support_Context_And_DbContext_In_Project_And_Folders_Layouts(
        bool foldersLayout, string area, string contextName, string expectedMessage)
    {
        var logicalPath = $"Databases/{area.Replace('.', '/')}/{contextName}.cs";
        var source = ContextSource(contextName).Replace("namespace Sample.Infra.Databases.QA;", $"namespace Sample.Infra.Databases.{area};", StringComparison.Ordinal);
        var compilation = Compilation(source, logicalPath).AddReferences(FrameworkReference, UtilsReference);
        compilation.AssertNoCompilerErrors();
        var project = new ConventionProject(true, "Sample.Infra", "Infra", "Sample.Infra", compilation.AssemblyName!, [])
        {
            DomainLayout = foldersLayout ? ConventionProject.FoldersLayout : ConventionProject.ProjectLayout
        };
        var facts = new ConventionFacts(compilation, project, new([PathInput(logicalPath, logicalPath)], []),
            AnalyzerTestCompilation.EmptyOptionsProvider, CancellationToken.None);
        ConventionContextAnalysis.Analyze(facts);
        if (expectedMessage.Length == 0)
        {
            facts.Diagnostics.Should().BeEmpty();
            return;
        }
        var diagnostic = facts.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("DRNCONVENTIONINPUT001");
        diagnostic.GetMessage().Should().Be(expectedMessage);
        diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan).Should().Be(contextName);
    }

    [Fact]
    public void Missing_Options_Constructor_Should_Have_One_Context_Diagnostic()
    {
        var facts = Facts("""
            namespace Sample.Infra.Databases.QA;
            public class QAContext : DRN.Framework.EntityFramework.Context.DrnContext<QAContext>
            {
                public QAContext() : base(null) { }
            }
            """);
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Where(item => item.Id == "DRNPERSISTENCE001").Should().ContainSingle();
    }

    [Theory]
    [DataInlineUnit(true, false, false)]
    [DataInlineUnit(true, true, false)]
    [DataInlineUnit(false, false, false)]
    [DataInlineUnit(false, true, false)]
    [DataInlineUnit(true, false, true)]
    public void Ef_Registration_And_Configuration_Should_Report_Independently(
        bool registered, bool forwardsBuilder, bool defaultDiscoverable)
    {
        var source = ContextSource("QAContext") + $$"""

            public class Category;
            public class CategoryConfig : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<Category>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder)
                {
                    {{(forwardsBuilder ? "new HelperConfig(1).Configure(builder);" : "")}}
                }
            }
            public class HelperConfig(int value) : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<Category>
            {
                {{(defaultDiscoverable ? "public HelperConfig() : this(1) { }" : "")}}
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Category> builder) { }
            }
            """;
        var registrationApi = registered ? "Microsoft.Extensions.DependencyInjection.EntityFrameworkServiceCollectionExtensions" : "Lookalike";
        var composition = $$"""
            using Microsoft.Extensions.DependencyInjection;
            namespace Sample.Infra.Import;
            public static class Composition
            {
                public static void Register(IServiceCollection services) => {{registrationApi}}.AddDbContext<ImportContext>(services);
            }
            public static class Lookalike { public static void AddDbContext<T>(IServiceCollection services) { } }
            """;
        var compilation = Compilation(source, "Databases/QA/Context.cs").AddSyntaxTrees(
            CSharpSyntaxTree.ParseText("namespace Sample.Infra.Import; public class ImportContext : Microsoft.EntityFrameworkCore.DbContext;",
                path: "Import/ImportContext.cs"),
            CSharpSyntaxTree.ParseText(composition, path: "Composition.g.cs"));
        var facts = Facts(compilation);
        var calls = new ConventionCallSites(facts, includeCompositionWithEf: true);
        ConventionPersistenceAnalysis.AnalyzeWithContexts(facts, calls);
        calls.ReadComposition().UnknownComposition.Should().BeTrue();

        var findings = facts.Diagnostics.Where(item => item.Id is "DRNPERSISTENCE001" or "DRNPERSISTENCE005")
            .Select(item => (item.Id, item.Location.SourceTree!.GetText().ToString(item.Location.SourceSpan)));
        var expected = new List<(string, string)>();
        if (registered) expected.Add(("DRNPERSISTENCE001", "ImportContext"));
        if (!forwardsBuilder && !defaultDiscoverable) expected.Add(("DRNPERSISTENCE005", "HelperConfig"));
        findings.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public void Two_Type_Ef_Registration_Should_Record_The_Implementation()
    {
        var compilation = Compilation("""
            using Microsoft.EntityFrameworkCore;
            using Microsoft.Extensions.DependencyInjection;
            namespace Sample.Infra.Import;
            public interface IStore { }
            public class ImportContext : DbContext, IStore;
            public static class Module
            {
                public static void Register(IServiceCollection services) => services.AddDbContext<IStore, ImportContext>();
            }
            """, "Import/ImportContext.cs");
        var calls = new ConventionCallSites(Facts(compilation));
        calls.ReadEfRegistrations().Select(context => context.Name).Should().Equal("ImportContext");
    }

    [Fact]
    public void Interrupted_Configuration_Walk_Should_Discard_Partial_Composition_Evidence()
    {
        var facts = Facts("""
            using DRN.Framework.Utils.DependencyInjection;
            using Microsoft.Extensions.DependencyInjection;
            namespace Sample.Infra;
            public static class InfraModule
            {
                public static IServiceCollection Register(IServiceCollection services)
                {
                    BeforeScan(services);
                    services.AddServicesWithAttributes();
                    return services;
                }
                private static void BeforeScan(IServiceCollection services) { }
            }
            """);
        var calls = new ConventionCallSites(facts, includeCompositionWithEf: true);
        Action interrupted = () => calls.ReadEfRegistrations((_, _, _, _, _) => throw new OperationCanceledException());
        interrupted.Should().Throw<OperationCanceledException>();
        var completed = calls.ReadComposition();
        completed.ModuleScan.Should().BeTrue();
        calls.ReadComposition().Should().BeSameAs(completed);
    }

    [Fact]
    public void ByRef_Options_Overload_Should_Not_Satisfy_The_Conventional_Constructor_Signature()
    {
        var facts = Facts("""
            namespace Sample.Infra.Databases.QA;
            public class QAContext : DRN.Framework.EntityFramework.Context.DrnContext<QAContext>
            {
                public QAContext() : base(null) { }
                public QAContext(ref Microsoft.EntityFrameworkCore.DbContextOptions<QAContext> options) : base(options) { }
            }
            """);
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Where(item => item.Id == "DRNPERSISTENCE001").Should().ContainSingle();
    }

    [Theory]
    [DataInline(false, false, "qualified")]
    [DataInline(false, true, "qualified")]
    [DataInline(true, false, "qualified")]
    [DataInline(true, true, "qualified")]
    [DataInline(false, false, "extension")]
    [DataInline(false, false, "conditional")]
    [DataInline(false, false, "alias")]
    [DataInline(false, false, "escaped")]
    [DataInline(false, false, "non-generic")]
    [DataInline(true, true, "non-generic")]
    [DataInline(false, false, "non-generic-only")]
    public void Ef_Registration_Should_Accept_Options_With_Additional_Injected_Dependencies(bool conventions, bool optionsLast, string form)
    {
        var registration = conventions
            ? "DRN.Framework.EntityFramework.Extensions.ServiceCollectionExtensions.AddDbContextWithConventions"
            : "Microsoft.Extensions.DependencyInjection.EntityFrameworkServiceCollectionExtensions.AddDbContext";
        var parameters = optionsLast
            ? "ITenant tenant, Microsoft.EntityFrameworkCore.DbContextOptions<QAContext> options"
            : "Microsoft.EntityFrameworkCore.DbContextOptions<QAContext> options, ITenant tenant";
        if (form.StartsWith("non-generic", StringComparison.Ordinal))
            parameters = parameters.Replace("DbContextOptions<QAContext>", "DbContextOptions", StringComparison.Ordinal);
        if (form == "non-generic-only") parameters = "Microsoft.EntityFrameworkCore.DbContextOptions options";
        var call = form switch
        {
            "extension" => "services.AddDbContext<QAContext>()",
            "conditional" => "services?.AddDbContext<QAContext>()",
            "alias" => "Ef.AddDbContext<QAContext>(services)",
            "escaped" => "services.@AddDbContext<QAContext>()",
            _ => registration + "<QAContext>(services)"
        };
        var facts = Facts($$"""
            using Microsoft.Extensions.DependencyInjection;
            using Ef = Microsoft.Extensions.DependencyInjection.EntityFrameworkServiceCollectionExtensions;
            namespace Sample.Infra.Databases.QA;
            public interface ITenant;
            public class QAContext : Microsoft.EntityFrameworkCore.DbContext, DRN.Framework.EntityFramework.Context.IDrnContext
            {
                public QAContext({{parameters}}) : base(options) { }
                public Microsoft.EntityFrameworkCore.DbSet<T> GetEntities<T>() where T : DRN.Framework.SharedKernel.Domain.SourceKnownEntity => Set<T>();
                public void ConfigureDesignTimeServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
            }
            public static class Composition
            {
                public static void Register(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                    => {{call}};
            }
            """);
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().NotContain(item => item.Id == "DRNPERSISTENCE001");
    }

    [Theory]
    [DataInline("Microsoft.EntityFrameworkCore.DbContextOptions<QAContext> options, ITenant tenant")]
    [DataInline("Microsoft.EntityFrameworkCore.DbContextOptions options")]
    public void Drn_Design_Time_Factory_Should_Still_Require_An_Options_Only_Constructor(string parameters)
    {
        var facts = Facts($$"""
            namespace Sample.Infra.Databases.QA;
            public interface ITenant;
            public class QAContext : DRN.Framework.EntityFramework.Context.DrnContext<QAContext>
            {
                public QAContext() : base(null) { }
                public QAContext({{parameters}}) : base(null) { }
            }
            """);
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Where(item => item.Id == "DRNPERSISTENCE001").Should().ContainSingle();
    }

    [Fact]
    public void Reasoned_Custom_Factory_Should_Preserve_The_Construction_Exception()
    {
        var facts = Facts("""
            namespace Sample.Infra.Databases.QA;
            public class QAContext : DRN.Framework.EntityFramework.Context.DrnContext<QAContext>
            {
                public QAContext() : base(null) { }
            }
            """, new ConventionInput("Context", "Sample.Infra.Databases.QA.QAContext",
                ImmutableDictionary<string, string>.Empty.Add("Factory", "Reviewed external factory")
                    .Add("Reason", "Host supplies options through its tested factory."), Location.None));
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().NotContain(item => item.Id == "DRNPERSISTENCE001");
    }

    [Theory]
    [DataInline("")]
    [DataInline("Configure(builder);")]
    public void Provider_Analysis_Should_Not_Confuse_Local_Absence_With_Complete_Composition(string optionsBody)
    {
        var facts = Facts(ContextSource("QAContext") + $$"""

            public static class Composition
            {
                public static void Register(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                {
                    Microsoft.Extensions.DependencyInjection.EntityFrameworkServiceCollectionExtensions.AddDbContext<QAContext>(
                        services, builder => { {{optionsBody}} });
                }
                private static void Configure(Microsoft.EntityFrameworkCore.DbContextOptionsBuilder builder) { }
            }
            """);
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().NotContain(item => item.Id == "DRNPERSISTENCE002");
    }

    [Theory]
    [DataInline("options", false)]
    [DataInline("null", true)]
    [DataInline("new Microsoft.EntityFrameworkCore.DbContextOptions<QAContext>()", true)]
    [DataInline("Configure(options)", false)]
    public void Selected_Drn_Factory_Should_Report_Provably_Discarded_Provider_Options(string forwarded, bool warning)
    {
        var facts = Facts(DiscardingContext(forwarded));
        ConventionContextAnalysis.Analyze(facts);
        var diagnostics = facts.Diagnostics.Where(item => item.Id == "DRNPERSISTENCE002").ToArray();
        diagnostics.Should().HaveCount(warning ? 1 : 0);
        if (!warning) return;
        diagnostics[0].GetMessage().Should().Contain("QAContext").And.Contain("Npgsql");
        diagnostics[0].Location.SourceTree!.GetText().ToString(diagnostics[0].Location.SourceSpan).Should().Be("QAContext");
        facts.Diagnostics.Should().NotContain(item => item.Id == "DRNPERSISTENCE001");
    }

    [Fact]
    public void Custom_OnConfiguring_Should_Prevent_A_Provider_Absence_Claim()
    {
        var facts = Facts(DiscardingContext("null", """
            protected override void OnConfiguring(Microsoft.EntityFrameworkCore.DbContextOptionsBuilder builder)
            {
                ConfigureProvider(builder);
            }
            private static void ConfigureProvider(Microsoft.EntityFrameworkCore.DbContextOptionsBuilder builder) { }
            """));
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().NotContain(item => item.Id == "DRNPERSISTENCE002");
    }

    [Fact]
    public void Reasoned_Custom_Factory_Should_Defer_The_Drn_Provider_Path()
    {
        var facts = Facts(DiscardingContext("null"), new ConventionInput("Context", "Sample.Infra.Databases.QA.QAContext",
            ImmutableDictionary<string, string>.Empty.Add("Factory", "Alternative reviewed construction")
                .Add("Reason", "Model validation covers the independently configured host factory."), Location.None));
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().NotContain(item => item.Id == "DRNPERSISTENCE002");
    }

    private static string DiscardingContext(string forwarded, string members = "") => $$"""
        namespace Sample.Infra.Databases.QA;
        public class QAContext : DRN.Framework.EntityFramework.Context.DrnContext<QAContext>
        {
            public QAContext() : base(null) { }
            public QAContext(Microsoft.EntityFrameworkCore.DbContextOptions<QAContext> options) : base({{forwarded}}) { }
            private static Microsoft.EntityFrameworkCore.DbContextOptions<QAContext> Configure(
                Microsoft.EntityFrameworkCore.DbContextOptions<QAContext> options) => options;
            {{members}}
        }
        """;

    [Theory]
    [DataInline("", true)]
    [DataInline("return;", true)]
    [DataInline("base.OnModelCreating(model);", false)]
    [DataInline("Forward(model);", false)]
    [DataInline("Unknown(model);", false)]
    public void Base_Model_Proof_Should_Distinguish_Omission_From_Forwarding_And_Unknown_Helpers(string body, bool warning)
    {
        var source = ContextSource("QAContext", $$"""
            protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder model) { {{body}} }
            private void Forward(Microsoft.EntityFrameworkCore.ModelBuilder model) { base.OnModelCreating(model); }
            protected virtual void Unknown(Microsoft.EntityFrameworkCore.ModelBuilder model) { }
            """);
        var facts = Facts(source);
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Count(item => item.Id == "DRNPERSISTENCE003").Should().Be(warning ? 1 : 0);
    }

    [Fact]
    public void Destinations_Should_Be_Tracked_Metadata_Without_Migration_Files()
    {
        var input = new ConventionInput("Context", "Sample.Infra.Databases.QA.QAContext",
            ImmutableDictionary<string, string>.Empty.Add("Repositories", "Databases/QA/Repositories")
                .Add("Migrations", "Databases/QA/Migrations"), Location.None);
        var facts = Facts(ContextSource("QAContext"), input);
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void Unknown_Logical_Paths_Should_Require_Explicit_Destinations_And_Bind_The_Context()
    {
        var facts = Facts(ContextSource("QAContext",
            "public Microsoft.EntityFrameworkCore.DbSet<DRN.Framework.SharedKernel.Domain.AggregateRoot> Entities => Set<DRN.Framework.SharedKernel.Domain.AggregateRoot>();") + """
            [Microsoft.EntityFrameworkCore.Infrastructure.DbContext(typeof(QAContext))]
            public class Snapshot : Microsoft.EntityFrameworkCore.Infrastructure.ModelSnapshot
            {
                protected override void BuildModel(Microsoft.EntityFrameworkCore.ModelBuilder builder) { }
            }
            """);
        ConventionContextAnalysis.Analyze(facts);
        var diagnostics = facts.Diagnostics.Where(item => item.Id == "DRNSTRUCTURE003").ToArray();
        diagnostics.Should().HaveCount(2);
        diagnostics.Should().OnlyContain(item => item.Properties["Target"] == "T:Sample.Infra.Databases.QA.QAContext");
        diagnostics.Select(item => item.GetMessage()).Should().Contain(item => item.Contains("Repositories destination"))
            .And.Contain(item => item.Contains("Databases/QA/Migrations"));
    }

    [Theory]
    [DataInline("", false)]
    [DataInline("public Microsoft.EntityFrameworkCore.DbSet<object> Rows => Set<object>();", false)]
    [DataInline("public static Microsoft.EntityFrameworkCore.DbSet<DRN.Framework.SharedKernel.Domain.AggregateRoot> Roots => null!;", false)]
    [DataInline("public Microsoft.EntityFrameworkCore.DbSet<DRN.Framework.SharedKernel.Domain.AggregateRoot> Roots => Set<DRN.Framework.SharedKernel.Domain.AggregateRoot>();", true)]
    public void Unknown_Repository_Destination_Should_Require_An_Aggregate_DbSet(string members, bool required)
    {
        var facts = Facts(ContextSource("QAContext", members));
        ConventionContextAnalysis.Analyze(facts);
        var diagnostics = facts.Diagnostics.Where(item => item.Id == "DRNSTRUCTURE003").ToArray();
        diagnostics.Count(item => item.GetMessage().Contains("Repositories destination")).Should().Be(required ? 1 : 0);
        diagnostics.Count(item => item.GetMessage().Contains("Databases/QA/Migrations")).Should().Be(0);
    }

    [Fact]
    public void Inherited_Aggregate_DbSet_Should_Require_A_Destination_When_Logical_Paths_Are_Unknown()
    {
        var facts = Facts("""
            namespace Sample.Infra.Databases.QA;
            public abstract class BaseContext<T>() : DRN.Framework.EntityFramework.Context.DrnContext<T>(null)
                where T : DRN.Framework.EntityFramework.Context.DrnContext<T>, new()
            {
                public Microsoft.EntityFrameworkCore.DbSet<DRN.Framework.SharedKernel.Domain.AggregateRoot> Roots => Set<DRN.Framework.SharedKernel.Domain.AggregateRoot>();
            }
            public class QAContext : BaseContext<QAContext>;
            """);
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().ContainSingle(item => item.Id == "DRNSTRUCTURE003" && item.GetMessage().Contains("Repositories destination"));
    }

    [Theory]
    [DataInline("QAContext", true)]
    [DataInline("OtherContext", false)]
    public void Unknown_Migration_Destination_Should_Be_Required_Only_For_The_Associated_Context(string target, bool required)
    {
        var facts = Facts(ContextSource("QAContext") + $$"""
            public class OtherContext : Microsoft.EntityFrameworkCore.DbContext;
            [Microsoft.EntityFrameworkCore.Infrastructure.DbContext(typeof({{target}}))]
            public class Snapshot : Microsoft.EntityFrameworkCore.Infrastructure.ModelSnapshot
            {
                protected override void BuildModel(Microsoft.EntityFrameworkCore.ModelBuilder builder) { }
            }
            """);
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Count(item => item.Id == "DRNSTRUCTURE003" &&
            item.Properties["Context"] == "Sample.Infra.Databases.QA.QAContext").Should().Be(required ? 1 : 0);
    }

    [Fact]
    public void Explicit_Migration_Destination_Should_Be_Validated_Without_Migration_Artifacts()
    {
        var input = new ConventionInput("Context", "Sample.Infra.Databases.QA.QAContext",
            ImmutableDictionary<string, string>.Empty.Add("Migrations", "Elsewhere/Migrations"), Location.None);
        var facts = Facts(ContextSource("QAContext"), input);
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNSTRUCTURE003");
    }

    private static string ContextSource(string name, string members = "") => $$"""
        namespace Sample.Infra.Databases.QA;
        public class {{name}} : DRN.Framework.EntityFramework.Context.DrnContext<{{name}}>
        {
            public {{name}}() : base(null) { }
            public {{name}}(Microsoft.EntityFrameworkCore.DbContextOptions<{{name}}> options) : base(options) { }
            {{members}}
        }
        """;

    [Theory]
    [DataInline(true)]
    [DataInline(false)]
    public void Identity_Context_Should_Preserve_Base_Model(bool forwards)
    {
        var facts = Facts($$"""
            namespace Sample.Infra.Identity;
            public class AuthenticationUser : Microsoft.AspNetCore.Identity.IdentityUser;
            public class IdentityContext : DRN.Framework.EntityFramework.Context.Identity.DrnContextIdentity<IdentityContext, AuthenticationUser>
            {
                public IdentityContext() : base(null) { }
                public IdentityContext(Microsoft.EntityFrameworkCore.DbContextOptions<IdentityContext> options) : base(options) { }
                protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder builder)
                {
                    {{(forwards ? "base.OnModelCreating(builder);" : "")}}
                }
            }
            """, new ConventionInput("Context", "Sample.Infra.Identity.IdentityContext", ImmutableDictionary<string, string>.Empty
                .Add("Repositories", "Databases/Identity/Repositories").Add("Migrations", "Databases/Identity/Migrations"), Location.None));
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().HaveCount(forwards ? 0 : 1);
        if (forwards) return;
        var diagnostic = facts.Diagnostics.Single();
        diagnostic.Id.Should().Be("DRNPERSISTENCE003");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Warning);
        diagnostic.GetMessage().Should().Be("Override 'OnModelCreating' has a proven path that omits the required base model configuration.");
        diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan).Should().Be("OnModelCreating");
    }

    [Fact]
    public void DataProtection_Shaped_Schema_Customization_Should_Preserve_The_Base_Call()
    {
        var facts = Facts("""
            namespace Sample.Infra.DataProtection;
            public class DataProtectionContext : DRN.Framework.EntityFramework.Context.DrnContext<DataProtectionContext>
            {
                public DataProtectionContext() : base(null) { }
                public DataProtectionContext(Microsoft.EntityFrameworkCore.DbContextOptions<DataProtectionContext> options) : base(options) { }
                protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder builder)
                {
                    base.OnModelCreating(builder);
                    Microsoft.EntityFrameworkCore.RelationalModelBuilderExtensions.HasDefaultSchema(builder, "__drn_data_protection_context");
                }
            }
            """, new ConventionInput("Context", "Sample.Infra.DataProtection.DataProtectionContext", ImmutableDictionary<string, string>.Empty
                .Add("Repositories", "Databases/DataProtection/Repositories").Add("Migrations", "Databases/DataProtection/Migrations"), Location.None));
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public void Closed_Generic_And_Nested_Contexts_Should_Use_Constructed_Options(bool nested)
    {
        var context = """
            public class QAContext : Intermediate<QAContext>
            {
                public QAContext() : base(null) { }
                public QAContext(Microsoft.EntityFrameworkCore.DbContextOptions<QAContext> options) : base(options) { }
            }
            """;
        var source = """
            namespace Sample.Infra.Databases.QA;
            public abstract class Intermediate<T> : DRN.Framework.EntityFramework.Context.DrnContext<T>
                where T : Intermediate<T>, new()
            {
                protected Intermediate(Microsoft.EntityFrameworkCore.DbContextOptions<T> options) : base(options) { }
            }
            """ + (nested ? "public class Container { " + context + " }" : context);
        var identity = "Sample.Infra.Databases.QA." + (nested ? "Container+" : "") + "QAContext";
        var facts = Facts(source, new ConventionInput("Context", identity, ImmutableDictionary<string, string>.Empty
            .Add("Repositories", "Databases/QA/Repositories").Add("Migrations", "Databases/QA/Migrations"), Location.None));
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void Direct_And_Inherited_IDrnContext_Should_Require_Context_Names_Without_Inventing_A_Factory()
    {
        var facts = Facts("""
            namespace Sample.Infra.Databases.QA;
            public class Store : Microsoft.EntityFrameworkCore.DbContext, DRN.Framework.EntityFramework.Context.IDrnContext
            {
                public Microsoft.EntityFrameworkCore.DbSet<T> GetEntities<T>() where T : DRN.Framework.SharedKernel.Domain.SourceKnownEntity => Set<T>();
                public void ConfigureDesignTimeServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
            }
            public class Descendant : Store;
            """);
        ConventionContextAnalysis.Analyze(facts);
        var names = facts.Diagnostics.Where(item => item.Id == "DRNSTRUCTURE002").ToArray();
        names.Should().HaveCount(2);
        names.Select(item => item.GetMessage()).Should().BeEquivalentTo(
            "Context 'Store' must have a nonempty name ending in 'Context'.",
            "Context 'Descendant' must have a nonempty name ending in 'Context'.");
        names.Should().OnlyContain(item => item.Severity == DiagnosticSeverity.Warning);
        facts.Diagnostics.Should().NotContain(item => item.Id == "DRNPERSISTENCE001" || item.Id == "DRNPERSISTENCE002");
    }

    [Fact]
    public void Compiler_New_Constraint_Error_Should_Not_Be_Duplicated_By_Construction_Diagnostic()
    {
        var compilation = Compilation("""
            namespace Sample.Infra.Databases.QA;
            public class QAContext : DRN.Framework.EntityFramework.Context.DrnContext<QAContext>
            {
                private QAContext() : base(null) { }
            }
            """).AddReferences(FrameworkReference);
        compilation.GetDiagnostics().Where(item => item.Severity == DiagnosticSeverity.Error).Should().ContainSingle()
            .Which.Id.Should().Be("CS0310");
        var facts = new ConventionFacts(compilation, new(true, "Sample.Infra", "Infra", "Sample.Infra", compilation.AssemblyName!, []),
            new([], []), AnalyzerTestCompilation.EmptyOptionsProvider, CancellationToken.None);
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().NotContain(item => item.Id == "DRNPERSISTENCE001");
    }

    [Fact]
    public void A_Context_Inside_An_Open_Generic_Container_Should_Not_Be_Treated_As_A_Constructible_Context()
    {
        var facts = Facts("""
            namespace Sample.Infra.Databases.QA;
            public class Container<T>
            {
                public class Store : DRN.Framework.EntityFramework.Context.DrnContext<Store>
                {
                    public Store() : base(null) { }
                    public Store(Microsoft.EntityFrameworkCore.DbContextOptions<Store> options) : base(options) { }
                }
            }
            """);
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInline("Repositories", "Databases/QA/Repositories", "Sample.Infra.Databases.QA.Repositories", false)]
    [DataInline("Migrations", "Databases/QA/Migrations", "Sample.Infra.Databases.QA.Migrations", false)]
    [DataInline("Migrations", "Databases\\QA\\Migrations", "Sample.Infra.Databases.QA.Migrations", false)]
    [DataInline("Repositories", "Other/Repositories", "Sample.Infra.Databases.QA.Repositories", true)]
    [DataInline("Migrations", "Other/Migrations", "Sample.Infra.Databases.QA.Migrations", true)]
    [DataInline("Repositories", "Databases/QA/Repositories", "Sample.Infra.Other.Repositories", true)]
    [DataInline("Migrations", "Databases/QA/Migrations", "Sample.Infra.Other.Migrations", true)]
    public void Conventional_Artifact_Destinations_Should_Be_Inferred_From_Logical_Paths_And_Namespaces(
        string kind, string directory, string artifactNamespace, bool requiresEntry)
    {
        var members = kind == "Repositories"
            ? "public Microsoft.EntityFrameworkCore.DbSet<DRN.Framework.SharedKernel.Domain.AggregateRoot> Roots => Set<DRN.Framework.SharedKernel.Domain.AggregateRoot>();"
            : "";
        var artifact = kind == "Repositories" ? """
            public class RootRepository(Sample.Infra.Databases.QA.QAContext context, DRN.Framework.Utils.Entity.IEntityUtils utils)
                : DRN.Framework.EntityFramework.Domain.SourceKnownRepository<Sample.Infra.Databases.QA.QAContext, DRN.Framework.SharedKernel.Domain.AggregateRoot>(context, utils);
            """ : """
            [Microsoft.EntityFrameworkCore.Infrastructure.DbContext(typeof(Sample.Infra.Databases.QA.QAContext))]
            public class Snapshot : Microsoft.EntityFrameworkCore.Infrastructure.ModelSnapshot
            {
                protected override void BuildModel(Microsoft.EntityFrameworkCore.ModelBuilder builder) { }
            }
            """;
        var compilation = Compilation(ContextSource("QAContext", members), "Context.cs")
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText((kind == "Migrations" ? "// <auto-generated/>\n" : "") +
                "namespace " + artifactNamespace + ";\n" + artifact, path: "Artifact.cs"));
        var facts = Facts(compilation, PathInput("Context.cs", "Databases/QA/Context.cs"), PathInput("Artifact.cs", directory + "/Artifact.cs"));
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Count(item => item.Id == "DRNSTRUCTURE003").Should().Be(requiresEntry ? 1 : 0);
    }

    [Theory]
    [DataInline("Databases/QA/Context.cs", "Databases/QA/Other.cs", false)]
    [DataInline("Databases/QA/Context.cs", "Other/Other.cs", true)]
    [DataInline("Other/Context.cs", "Other/Other.cs", true)]
    public void Repository_Destination_Without_Artifacts_Should_Require_An_Unambiguous_Conventional_Context_Home(
        string firstPath, string secondPath, bool requiresEntry)
    {
        var source = ContextSource("QAContext",
            "public Microsoft.EntityFrameworkCore.DbSet<DRN.Framework.SharedKernel.Domain.AggregateRoot> Roots => Set<DRN.Framework.SharedKernel.Domain.AggregateRoot>();")
            .Replace("public class QAContext", "public partial class QAContext", StringComparison.Ordinal);
        var compilation = Compilation(source, "Context.cs").AddSyntaxTrees(CSharpSyntaxTree.ParseText(
            "namespace Sample.Infra.Databases.QA; public partial class QAContext;", path: "Other.cs"));
        var facts = Facts(compilation, PathInput("Context.cs", firstPath), PathInput("Other.cs", secondPath));
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Count(item => item.Id == "DRNSTRUCTURE003").Should().Be(requiresEntry ? 1 : 0);
    }

    [Theory]
    [DataInline("Repositories", "Databases/QA/Repositories", "", false)]
    [DataInline("Repositories", "Other/Repositories", "", true)]
    [DataInline("Repositories", "Other/Repositories", "Reviewed alternate destination", false)]
    [DataInline("Migrations", "Other/Migrations", "", true)]
    [DataInline("Migrations", "Other/Migrations", "Reviewed alternate destination", false)]
    [DataInline("Migrations", "../Migrations", "Reviewed alternate destination", true)]
    public void Explicit_Destinations_Should_Remain_Validated_Even_Without_Artifacts(string kind, string path, string reason, bool invalid)
    {
        var input = new ConventionInput("Context", "Sample.Infra.Databases.QA.QAContext",
            ImmutableDictionary<string, string>.Empty.Add(kind, path).Add("Reason", reason), Location.None);
        var facts = Facts(ContextSource("QAContext"), input, PathInput("Databases/QA/Context.cs", "Databases/QA/Context.cs"));
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Count(item => item.Id == "DRNSTRUCTURE003").Should().Be(invalid ? 1 : 0);
    }

    [Theory]
    [DataInlineUnit("Repositories", "", "", false)]
    [DataInlineUnit("Repositories", "Legacy/Repositories", "", true)]
    [DataInlineUnit("Repositories", "Legacy/Repositories", "Existing repository folder", false)]
    [DataInlineUnit("Migrations", "Legacy/Migrations", "", true)]
    [DataInlineUnit("Migrations", "Legacy/Migrations", "Existing migrations", false)]
    [DataInlineUnit("Migrations", "../Migrations", "Existing migrations", true)]
    public void Context_Without_An_Owner_Should_Validate_Only_Explicit_Destinations(string kind, string path, string reason, bool invalid)
    {
        var input = new ConventionInput("Context", "Sample.Infra.StoreContext",
            ImmutableDictionary<string, string>.Empty.Add(kind, path).Add("Reason", reason), Location.None);
        var source = ContextSource("StoreContext").Replace("namespace Sample.Infra.Databases.QA;", "namespace Sample.Infra;", StringComparison.Ordinal);
        var facts = Facts(Compilation(source, "StoreContext.cs"), input, PathInput("StoreContext.cs", "StoreContext.cs"));
        facts.Owner(facts.Compilation.GetTypeByMetadataName("Sample.Infra.StoreContext")!).Should().BeNull();
        ConventionContextAnalysis.Analyze(facts);
        var diagnostics = facts.Diagnostics.Where(item => item.Id == "DRNSTRUCTURE003");
        if (invalid) diagnostics.Should().ContainSingle().Which.GetMessage().Should().Contain($"Set {kind} to a project-relative path and provide a Reason");
        else diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("Sample.Migrations", "", "", true)]
    [DataInlineUnit("Sample.Infra", "", "", false)]
    [DataInlineUnit("Sample.Migrations", "Legacy/Migrations", "", true)]
    [DataInlineUnit("Sample.Migrations", "Legacy/Migrations", "Separate migrations assembly", false)]
    public void Context_Without_An_Owner_Should_Require_Explicit_Migrations_For_Separate_Migrations_Assembly(
        string migrationsAssembly, string migrations, string reason, bool invalid)
    {
        var fields = ImmutableDictionary<string, string>.Empty
            .Add("MigrationsAssembly", migrationsAssembly)
            .Add("Migrations", migrations)
            .Add("Reason", reason);
        var input = new ConventionInput("Context", "Sample.Infra.StoreContext", fields, Location.None);
        var source = ContextSource("StoreContext").Replace("namespace Sample.Infra.Databases.QA;", "namespace Sample.Infra;", StringComparison.Ordinal);
        var facts = Facts(Compilation(source, "StoreContext.cs").WithAssemblyName("Sample.Infra"), input, PathInput("StoreContext.cs", "StoreContext.cs"));
        facts.Owner(facts.Compilation.GetTypeByMetadataName("Sample.Infra.StoreContext")!).Should().BeNull();
        ConventionContextAnalysis.Analyze(facts);
        var diagnostics = facts.Diagnostics.Where(item => item.Id == "DRNSTRUCTURE003");
        if (invalid) diagnostics.Should().ContainSingle().Which.GetMessage().Should().Contain("Set Migrations to a project-relative path and provide a Reason");
        else diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void Split_Role_And_Link_Paths_Should_Supply_Conventional_Destinations()
    {
        var source = ContextSource("QAContext",
            "public Microsoft.EntityFrameworkCore.DbSet<DRN.Framework.SharedKernel.Domain.AggregateRoot> Roots => Set<DRN.Framework.SharedKernel.Domain.AggregateRoot>();");
        var role = new ConventionInput("Role", "Infra", ImmutableDictionary<string, string>.Empty
            .Add("NamespacePrefix", "Sample.Infra").Add("LogicalPathPrefix", "Layers\\Storage"), Location.None);
        var facts = Facts(Compilation(source, "/external/Context.cs"), role,
            PathInput("/external/Context.cs", "Layers/Storage/Databases/QA/Context.cs"));
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("Databases/QA/Repositories", false)]
    [DataInlineUnit("Other/Repositories", true)]
    public void Bound_Repository_Without_A_DbSet_Should_Require_A_Valid_Destination(string directory, bool invalid)
    {
        var repository = """
            namespace Sample.Infra.Databases.QA.Repositories;
            public class OrderEntity : DRN.Framework.SharedKernel.Domain.AggregateRoot { public override DRN.Framework.SharedKernel.Domain.Dto ToDto() => new(this); }
            public class OrderRepository(QAContext context, DRN.Framework.Utils.Entity.IEntityUtils utils)
                : DRN.Framework.EntityFramework.Domain.SourceKnownRepository<QAContext, OrderEntity>(context, utils);
            """;
        var compilation = Compilation(ContextSource("QAContext"), "Databases/QA/Context.cs")
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(repository, path: "Repository.cs"));
        var facts = Facts(compilation, PathInput("Databases/QA/Context.cs", "Databases/QA/Context.cs"),
            PathInput("Repository.cs", directory + "/Repository.cs"));
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Count(item => item.Id == "DRNSTRUCTURE003").Should().Be(invalid ? 1 : 0);
    }

    [Theory]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(false, true)]
    public void Logical_Home_Should_Ignore_Only_Generated_Partial_Declarations(bool generated, bool invalid)
    {
        var source = ContextSource("QAContext",
                "public Microsoft.EntityFrameworkCore.DbSet<DRN.Framework.SharedKernel.Domain.AggregateRoot> Roots => Set<DRN.Framework.SharedKernel.Domain.AggregateRoot>();")
            .Replace("public class QAContext", "public partial class QAContext", StringComparison.Ordinal);
        var partial = (generated ? "// <auto-generated/>\n" : "") +
            "namespace Sample.Infra.Databases.QA; public partial class QAContext;";
        var compilation = Compilation(source, "Databases/QA/Context.cs")
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(partial, path: "Other/Partial.cs"));
        var facts = Facts(compilation, PathInput("Databases/QA/Context.cs", "Databases/QA/Context.cs"));
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Count(item => item.Id == "DRNSTRUCTURE003").Should().Be(invalid ? 1 : 0);
    }

    private static ConventionInput PathInput(string source, string logical) => new("Path", source,
        ImmutableDictionary<string, string>.Empty.Add("LogicalPath", logical), Location.None);

    [Fact]
    public void Separate_Migration_Assembly_Should_Require_An_Explicit_Destination()
    {
        var input = new ConventionInput("Context", "Sample.Infra.Databases.QA.QAContext",
            ImmutableDictionary<string, string>.Empty.Add("MigrationsAssembly", "Sample.Migrations"), Location.None);
        var facts = Facts(ContextSource("QAContext"), input, PathInput("Databases/QA/Context.cs", "Databases/QA/Context.cs"));
        ConventionContextAnalysis.Analyze(facts);
        facts.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNSTRUCTURE003");
    }

    private static ConventionFacts Facts(string source, params ConventionInput[] inputs) =>
        Facts(Compilation(source, "Databases/QA/Context.cs"), inputs);

    private static ConventionFacts Facts(CSharpCompilation compilation, params ConventionInput[] inputs)
    {
        compilation = compilation.AddReferences(FrameworkReference, UtilsReference);
        compilation.AssertNoCompilerErrors();
        var project = new ConventionProject(true, "Sample.Infra", "Infra", "Sample.Infra", compilation.AssemblyName!, []);
        return new(compilation, project, new([.. inputs], []), AnalyzerTestCompilation.EmptyOptionsProvider, CancellationToken.None);
    }
}
