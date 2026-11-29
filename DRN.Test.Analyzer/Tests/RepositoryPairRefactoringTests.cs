using System.Diagnostics.CodeAnalysis;
using DRN.Framework.SharedKernel.CodeFixes;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeRefactorings;
using Microsoft.CodeAnalysis.Text;
using static DRN.Test.Analyzer.Tests.AnalyzerTestCompilation;

namespace DRN.Test.Analyzer.Tests;

[SuppressMessage("ReSharper", "AccessToDisposedClosure")]
public sealed class RepositoryPairRefactoringTests
{
    private static MetadataReference FrameworkReference => AnalyzerTestCompilation.EntityFrameworkReference;
    private static MetadataReference UtilsReference => AnalyzerTestCompilation.UtilsReference;

    private const string EntitySource = """
        namespace Sample.Domain.QA.Order;
        [System.ComponentModel.DataAnnotations.Schema.Table("orders")]
        public class OrderEntity : DRN.Framework.SharedKernel.Domain.AggregateRoot { public override DRN.Framework.SharedKernel.Domain.Dto ToDto() => new(this); }
        """;

    [Fact]
    public async Task Selected_Persistence_Bundle_Should_Add_Three_Files_In_One_Solution_And_Be_Idempotent()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        (await Actions(entity)).Should().ContainSingle();
        var action = (await Actions(entity, bundles: true)).Should().ContainSingle().Which;
        action.Title.Should().StartWith("Add scoped repository pair and entity configuration:")
            .And.Contain("Sample.Infra.Databases.QA.QAContext").And.Contain("QA/Repositories/OrderRepository.cs")
            .And.Contain("QA/Configurations/OrderConfig.cs");
        var changed = await action.GetChangedSolutionAsync();
        var changes = changed.GetChanges(workspace.CurrentSolution).GetProjectChanges().ToArray();
        changes.Should().HaveCount(2);
        changes.Sum(change => change.GetAddedDocuments().Count()).Should().Be(3);
        changes.Should().OnlyContain(change => !change.GetChangedDocuments().Any() && !change.GetRemovedDocuments().Any() &&
            !change.GetAddedProjectReferences().Any() && !change.GetChangedAdditionalDocuments().Any());
        var domain = changed.Projects.Single(project => project.Name == "Sample.Domain");
        var infra = changed.Projects.Single(project => project.Name == "Sample.Infra");
        domain.Documents.Should().ContainSingle(document => document.Name == "IOrderRepository.cs");
        var repository = infra.Documents.Single(document => document.Name == "OrderRepository.cs");
        repository.Folders.Should().Equal("Databases", "QA", "Repositories");
        var configuration = infra.Documents.Single(document => document.Name == "OrderConfig.cs");
        configuration.Folders.Should().Equal("Databases", "QA", "Configurations");
        configuration.FilePath.Should().Be(SourcePath("Sample.Infra/Databases/QA/Configurations/OrderConfig.cs"));
        (await configuration.GetTextAsync()).ToString().Should().Contain("IEntityTypeConfiguration<global::Sample.Domain.QA.Order.OrderEntity>")
            .And.NotContain("HasKey").And.NotContain("ToTable");
        (await changed.GetDocument(entity.Id)!.GetTextAsync()).ToString().Should().Be(EntitySource);
        (await domain.GetCompilationAsync())!.AssertNoCompilerErrors();
        (await infra.GetCompilationAsync())!.AssertNoCompilerErrors();
        workspace.TryApplyChanges(changed).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(entity.Id)!, bundles: true)).Should().BeEmpty();
        (await Actions(workspace.CurrentSolution.GetDocument(entity.Id)!)).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("Sample.Domain", "QA", false)]
    [DataInlineUnit("Sample.Infra", "QA", false)]
    [DataInlineUnit("Sample.Domain", "Order", true)]
    [DataInlineUnit("Sample.Infra", "Repositories", true)]
    public async Task Repository_Pair_And_Bundle_Check_Aliases_In_Both_Target_Projects(string projectName, string alias, bool offered)
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace, destination: false);
        var project = workspace.CurrentSolution.Projects.Single(candidate => candidate.Name == projectName);
        workspace.TryApplyChanges(project.WithSubdomainAlias(alias, "Shipping")).Should().BeTrue();
        var current = workspace.CurrentSolution.GetDocument(entity.Id)!;
        var pairs = await Actions(current);
        var bundles = await Actions(current, bundles: true);
        if (offered)
        {
            pairs.Should().ContainSingle();
            bundles.Should().ContainSingle();
        }
        else
        {
            pairs.Should().BeEmpty();
            bundles.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Configuration_Collision_Should_Decline_The_Bundle_While_Keeping_The_Standalone_Pair()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var collision = infra.AddAdditionalDocument("orderconfig.cs", "// retained", filePath:
            SourcePath("Sample.Infra/Databases/QA/Configurations/orderconfig.cs"));
        workspace.TryApplyChanges(collision.Project.Solution).Should().BeTrue();
        var currentEntity = workspace.CurrentSolution.GetDocument(entity.Id)!;
        (await Actions(currentEntity, bundles: true)).Should().BeEmpty();
        (await Actions(currentEntity)).Should().ContainSingle();
        (await workspace.CurrentSolution.GetAdditionalDocument(collision.Id)!.GetTextAsync()).ToString().Should().Be("// retained");
    }

    [Fact]
    public async Task Existing_Mapping_Should_Not_Be_Hidden_By_An_Empty_Bundled_Configuration()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var mapping = infra.AddDocument("Existing.cs", """
            namespace Sample.Infra.Other;
            public class Existing : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<Sample.Domain.QA.Order.OrderEntity>
            {
                public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Sample.Domain.QA.Order.OrderEntity> builder) { }
            }
            """, filePath: SourcePath("Sample.Infra/Other/Existing.cs"));
        workspace.TryApplyChanges(mapping.Project.Solution).Should().BeTrue();
        var current = workspace.CurrentSolution.GetDocument(entity.Id)!;
        (await Actions(current, bundles: true)).Should().BeEmpty();
        (await Actions(current)).Should().ContainSingle();
    }

    [Fact]
    public async Task Stale_Bundle_Should_Not_Create_Any_Of_Its_Three_Files()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var action = (await Actions(entity, bundles: true)).Single();
        var concurrent = entity.WithText(SourceText.From(EntitySource + "\n// concurrent edit"));
        workspace.TryApplyChanges(concurrent.Project.Solution).Should().BeTrue();
        var changed = await action.GetChangedSolutionAsync();
        changed.Projects.SelectMany(project => project.Documents).Should().NotContain(document =>
            document.Name == "IOrderRepository.cs" || document.Name == "OrderRepository.cs" || document.Name == "OrderConfig.cs");
        (await changed.GetDocument(entity.Id)!.GetTextAsync()).ToString().Should().EndWith("// concurrent edit");
    }

    [Fact]
    public async Task Canceled_Bundle_Should_Not_Apply_A_Partial_Transaction()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var action = (await Actions(entity, bundles: true)).Single();
        var snapshot = workspace.CurrentSolution;
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var apply = async () => await action.GetOperationsAsync(cancellation.Token);
        await apply.Should().ThrowAsync<OperationCanceledException>();
        workspace.CurrentSolution.Should().BeSameAs(snapshot);
    }

    [Fact]
    public async Task Cqrs_Contexts_Sharing_A_Feature_Should_Not_Generate_An_Isolated_Configuration()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace, cqrs: true);
        var actions = await Actions(entity, bundles: true);
        actions.Should().BeEmpty();
    }

    [Fact]
    public async Task Shared_Model_Configuration_Should_Not_Be_Bundled_As_A_Single_Context_Choice()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var document = infra.AddDocument("QAReadContext.cs", """
            namespace Sample.Infra.Databases.QA;
            public class QAReadContext() : DRN.Framework.EntityFramework.Context.DrnContext<QAReadContext>(null)
            {
                public Microsoft.EntityFrameworkCore.DbSet<Sample.Domain.QA.Order.OrderEntity> Orders { get; set; }
            }
            """, filePath: SourcePath("Sample.Infra/Databases/QA/QAReadContext.cs"));
        workspace.TryApplyChanges(document.Project.Solution).Should().BeTrue();
        var current = workspace.CurrentSolution.GetDocument(entity.Id)!;
        (await Actions(current, bundles: true)).Should().BeEmpty();
        (await Actions(current)).Should().ContainSingle();
    }

    [Fact]
    public async Task Selected_Repository_Pair_Should_Be_One_Compiling_Solution_Change_And_Idempotent()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var action = (await Actions(entity)).Should().ContainSingle().Which;
        action.Title.Should().Contain("IOrderRepository + OrderRepository").And.Contain("Sample.Infra.Databases.QA.QAContext");
        var changed = await action.GetChangedSolutionAsync();
        var changes = changed.GetChanges(workspace.CurrentSolution).GetProjectChanges().ToArray();
        changes.Should().HaveCount(2);
        changes.Should().OnlyContain(change => change.GetAddedDocuments().Count() == 1 && !change.GetChangedDocuments().Any() &&
            !change.GetAddedProjectReferences().Any() && !change.GetRemovedDocuments().Any());
        var contract = changed.Projects.SelectMany(project => project.Documents).Single(document => document.Name == "IOrderRepository.cs");
        var implementation = changed.Projects.SelectMany(project => project.Documents).Single(document => document.Name == "OrderRepository.cs");
        contract.FilePath.Should().Be(SourcePath("Sample.Domain/QA/Order/IOrderRepository.cs"));
        implementation.FilePath.Should().Be(SourcePath("Sample.Infra/Databases/QA/Repositories/OrderRepository.cs"));
        (await changed.GetDocument(entity.Id)!.GetTextAsync()).ToString().Should().Be(EntitySource);
        var source = (await implementation.GetTextAsync()).ToString();
        source.Should().Contain("Scoped<global::Sample.Domain.QA.Order.IOrderRepository>")
            .And.Contain("SourceKnownRepository<global::Sample.Infra.Databases.QA.QAContext, global::Sample.Domain.QA.Order.OrderEntity>")
            .And.Contain(": base(context, utils)").And.NotContain("NotImplementedException").And.NotContain("Settings");
        (await contract.Project.GetCompilationAsync())!.AssertNoCompilerErrors();
        (await implementation.Project.GetCompilationAsync())!.AssertNoCompilerErrors();
        workspace.TryApplyChanges(changed).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(entity.Id)!)).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("QA.Archive.Order", "QA/Archive/Order")]
    [DataInlineUnit("QA.Orders", "QA/Orders")]
    [DataInlineUnit("QA.Order", "QA/Archive/Order")]
    public async Task Misplaced_Domain_Aggregate_Should_Decline_Pair_And_Bundle(string area, string folder)
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var context = infra.Documents.Single(document => document.Name == "QAContext.cs");
        var source = EntitySource.Replace("Sample.Domain.QA.Order;", "Sample.Domain." + area + ";", StringComparison.Ordinal);
        var contextSource = (await context.GetTextAsync()).ToString()
            .Replace("Sample.Domain.QA.Order.OrderEntity", "Sample.Domain." + area + ".OrderEntity", StringComparison.Ordinal);
        var solution = entity.WithFilePath(SourcePath("Sample.Domain", folder, "OrderEntity.cs")).Project.Solution
            .WithDocumentText(entity.Id, SourceText.From(source))
            .WithDocumentText(context.Id, SourceText.From(contextSource));
        workspace.TryApplyChanges(solution).Should().BeTrue();
        foreach (var project in workspace.CurrentSolution.Projects)
            (await project.GetCompilationAsync())!.AssertNoCompilerErrors();
        var current = workspace.CurrentSolution.GetDocument(entity.Id)!;
        (await Actions(current)).Should().BeEmpty();
        (await Actions(current, bundles: true)).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("QA/Order", true)]
    [DataInlineUnit("QA/Archive/Order", false)]
    public async Task Domain_Link_Path_Should_Agree_With_The_Repository_Destination(string directory, bool offered)
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var inputs = entity.Project.AddAdditionalDocument("DrnConventionInputs.g.cs", $"""
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Path({SourcePathLiteral("Sample.Domain/QA/Order/OrderEntity.cs")}, LogicalPath = "{directory}/OrderEntity.cs")]
            """, filePath: SourcePath("Sample.Domain/obj/DrnConventionInputs.g.cs"));
        workspace.TryApplyChanges(inputs.Project.Solution).Should().BeTrue();
        var current = workspace.CurrentSolution.GetDocument(entity.Id)!;
        (await Actions(current)).Should().HaveCount(offered ? 1 : 0);
        (await Actions(current, bundles: true)).Should().HaveCount(offered ? 1 : 0);
    }

    [Fact]
    public async Task Producer_Role_Override_Should_Decline_Pair_And_Bundle()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var domain = entity.Project.AddDocument("AssemblyInfo.cs",
            """[assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.Role.Domain", "Sample.Domain")]""",
            filePath: SourcePath("Sample.Domain/Properties/AssemblyInfo.cs")).Project;
        workspace.TryApplyChanges(domain.Solution).Should().BeTrue();
        var current = workspace.CurrentSolution.GetDocument(entity.Id)!;
        (await current.Project.GetCompilationAsync())!.AssertNoCompilerErrors();
        (await Actions(current)).Should().BeEmpty();
        (await Actions(current, bundles: true)).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(false, false)]
    public async Task Missing_Membership_Should_Not_Offer_Partial_Scaffolding(bool membership, bool destination)
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace, membership: membership, destination: destination);
        (await Actions(entity)).Should().BeEmpty();
        workspace.CurrentSolution.Projects.SelectMany(project => project.Documents).Should()
            .NotContain(document => document.Name == "IOrderRepository.cs" || document.Name == "OrderRepository.cs");
    }

    [Theory]
    [DataInlineUnit(false, false, false)]
    [DataInlineUnit(false, true, false)]
    [DataInlineUnit(true, false, false)]
    [DataInlineUnit(true, true, false)]
    [DataInlineUnit(true, false, true)]
    [DataInlineUnit(true, true, true)]
    public async Task DbSet_Membership_Should_Require_Exact_Declared_Type_Or_Explicit_Inclusion(
        bool derivedSet, bool inherited, bool explicitInclusion)
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var context = infra.Documents.Single(document => document.Name == "QAContext.cs");
        var setType = derivedSet ? "CustomSet" : "Microsoft.EntityFrameworkCore.DbSet";
        var member = $"public {setType}<Sample.Domain.QA.Order.OrderEntity> Orders {{ get; set; }}";
        var inclusion = explicitInclusion
            ? "[DRN.Framework.EntityFramework.Attributes.SourceKnownPersistence(typeof(Sample.Domain.QA.Order.OrderEntity))]"
            : "";
        var source = $$"""
            namespace Sample.Infra.Databases.QA;
            public abstract class CustomSet<TEntity> : Microsoft.EntityFrameworkCore.DbSet<TEntity> where TEntity : class { }
            public abstract class BaseContext : DRN.Framework.EntityFramework.Context.DrnContext<QAContext>
            {
                protected BaseContext() : base(null) { }
                {{(inherited ? member : "")}}
            }
            {{inclusion}}
            public class QAContext : BaseContext
            {
                {{(inherited ? "" : member)}}
            }
            """;
        workspace.TryApplyChanges(context.WithText(SourceText.From(source)).Project.Solution).Should().BeTrue();
        var current = workspace.CurrentSolution.GetDocument(entity.Id)!;
        var currentInfra = workspace.CurrentSolution.GetProject(infra.Id)!;
        (await currentInfra.GetCompilationAsync())!.AssertNoCompilerErrors();
        var expectedCount = !derivedSet || explicitInclusion ? 1 : 0;
        (await Actions(current)).Should().HaveCount(expectedCount);
        (await Actions(current, bundles: true)).Should().HaveCount(expectedCount);
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Conventional_Repository_Destination_Should_Not_Require_Explicit_Metadata(bool contextRecord)
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace, destination: false);
        if (contextRecord)
        {
            var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
            var input = infra.AddAdditionalDocument("DrnConventionInputs.g.cs", """
                [assembly: DRN.Conventions.Version("1")]
                [assembly: DRN.Conventions.Context("Sample.Infra.Databases.QA.QAContext", Migrations = "Databases/QA/Migrations")]
                """);
            workspace.TryApplyChanges(input.Project.Solution).Should().BeTrue();
            entity = workspace.CurrentSolution.GetDocument(entity.Id)!;
        }
        var action = (await Actions(entity)).Should().ContainSingle().Which;
        var changed = await action.GetChangedSolutionAsync();
        var implementation = changed.Projects.Single(project => project.Name == "Sample.Infra")
            .Documents.Single(document => document.Name == "OrderRepository.cs");
        implementation.FilePath.Should().Be(SourcePath("Sample.Infra/Databases/QA/Repositories/OrderRepository.cs"));
        foreach (var project in changed.Projects)
            (await project.GetCompilationAsync())!.AssertNoCompilerErrors();
    }

    [Fact]
    public async Task Nonconventional_Context_Home_Should_Not_Guess_A_Repository_Destination()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace, destination: false);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var context = infra.Documents.Single(document => document.Name == "QAContext.cs");
        workspace.TryApplyChanges(context.WithFilePath(SourcePath("Sample.Infra/Legacy/QAContext.cs")).Project.Solution).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(entity.Id)!)).Should().BeEmpty();
    }

    [Fact]
    public async Task Collision_In_One_Project_Should_Block_The_Whole_Pair()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var collision = infra.AddDocument("orderrepository.cs", "// existing content", filePath: SourcePath("Sample.Infra/Databases/QA/Repositories/orderrepository.cs"));
        workspace.TryApplyChanges(collision.Project.Solution).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(entity.Id)!)).Should().BeEmpty();
        workspace.CurrentSolution.Projects.SelectMany(project => project.Documents).Should().NotContain(document => document.Name == "IOrderRepository.cs");
    }

    [Fact]
    public async Task Stale_Preview_Should_Preserve_Concurrent_Content_Without_Creating_Either_File()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var action = (await Actions(entity)).Single();
        var changedEntity = entity.WithText(SourceText.From(EntitySource + "\n// concurrent edit"));
        workspace.TryApplyChanges(changedEntity.Project.Solution).Should().BeTrue();
        var changed = await action.GetChangedSolutionAsync();
        changed.Projects.SelectMany(project => project.Documents).Should().NotContain(document =>
            document.Name == "IOrderRepository.cs" || document.Name == "OrderRepository.cs");
        (await changed.GetDocument(entity.Id)!.GetTextAsync()).ToString().Should().EndWith("// concurrent edit");
    }

    [Fact]
    public async Task Cancellation_Should_Not_Apply_Either_Project_Edit()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var action = (await Actions(entity)).Single();
        var snapshot = workspace.CurrentSolution;
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var apply = async () => await action.GetOperationsAsync(cancellation.Token);
        await apply.Should().ThrowAsync<OperationCanceledException>();
        workspace.CurrentSolution.Should().BeSameAs(snapshot);
    }

    [Fact]
    public async Task Cqrs_Contexts_Should_Be_Explicit_Choices_Within_The_Same_Feature()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace, cqrs: true);
        var actions = await Actions(entity);
        actions.Should().HaveCount(2);
        actions.Should().Contain(action => action.Title.Contains("Sample.Infra.Databases.QA.ReadContext", StringComparison.Ordinal));
        actions.Should().Contain(action => action.Title.Contains("Sample.Infra.Databases.QA.WriteContext", StringComparison.Ordinal));
        var changed = await actions.Single(action => action.Title.Contains("ReadContext", StringComparison.Ordinal)).GetChangedSolutionAsync();
        changed.Projects.SelectMany(project => project.Documents).Single(document => document.Name == "OrderRepository.cs")
            .FilePath.Should().Be(SourcePath("Sample.Infra/Databases/QA/Repositories/OrderRepository.cs"));
    }

    [Fact]
    public async Task Unmapped_Cqrs_Context_Should_Not_Become_An_Implicit_Ownership_Choice()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace, cqrs: true);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var inputs = infra.AdditionalDocuments.Single();
        var content = (await inputs.GetTextAsync()).ToString().Replace(", Subdomain = \"QA\", Reason = \"CQRS context in QA.\"", "", StringComparison.Ordinal);
        workspace.TryApplyChanges(infra.Solution.WithAdditionalDocumentText(inputs.Id, SourceText.From(content))).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(entity.Id)!)).Should().BeEmpty();
    }

    [Fact]
    public async Task Alias_Only_Domain_Reference_Should_Not_Generate_Global_Type_Uses()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var context = infra.Documents.Single();
        var source = "extern alias DomainAlias;\n" + (await context.GetTextAsync()).ToString()
            .Replace("Sample.Domain.QA.Order.OrderEntity", "DomainAlias::Sample.Domain.QA.Order.OrderEntity", StringComparison.Ordinal);
        var changed = context.WithText(SourceText.From(source)).Project.WithProjectReferences(
            [new ProjectReference(entity.Project.Id, ["DomainAlias"])]).Solution;
        workspace.TryApplyChanges(changed).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(entity.Id)!)).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder builder) => base.OnModelCreating(builder);", true)]
    [DataInlineUnit("protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder builder) { base.OnModelCreating(builder); builder.Ignore<Sample.Domain.QA.Order.OrderEntity>(); }", false)]
    public async Task Context_Override_Should_Require_Exact_Base_Forwarding(string members, bool supported)
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace, contextMembers: members);
        var actions = await Actions(entity);
        actions.Should().HaveCount(supported ? 1 : 0);
        if (!supported) return;
        var changed = await actions[0].GetChangedSolutionAsync();
        (await changed.GetDocument(entity.Id)!.GetTextAsync()).ToString().Should().Be(EntitySource);
        var context = changed.Projects.SelectMany(project => project.Documents).Single(document => document.Name == "QAContext.cs");
        (await context.GetTextAsync()).ToString().Should().Contain(members);
    }

    [Theory]
    [DataInlineUnit("[assembly: DRN.Conventions.Role(\"Infra\", NamespacePrefix = \"Sample.Infra\", LogicalPathPrefix = \"Storage\")]")]
    [DataInlineUnit("[assembly: DRN.Conventions.Ownership(\"Sample.Infra.Databases.QA.QAContext\", Subdomain = \"Billing\", Reason = \"Reviewed ownership alias\")]")]
    public async Task Split_Roles_Or_Conflicting_Ownership_Should_Not_Use_Default_Pair_Placement(string record)
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var inputs = infra.AdditionalDocuments.Single();
        var text = (await inputs.GetTextAsync()).ToString();
        var changed = infra.Solution.WithAdditionalDocumentText(inputs.Id, SourceText.From(text + "\n" + record));
        workspace.TryApplyChanges(changed).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(entity.Id)!)).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("Sample.Domain", "namespace Sample.Domain.QA.Order.IOrderRepository { public class Detail; }")]
    [DataInlineUnit("Sample.Infra", "namespace Sample.Infra.Databases.QA.Repositories.OrderRepository { public class Detail; }")]
    [DataInlineUnit("Sample.Infra", "namespace Sample.Infra.Databases.QA { public class Repositories; }")]
    [DataInlineUnit("Sample.Infra", "namespace Sample.Infra.Databases.QA { public class repositories; }")]
    public async Task Leaf_And_Namespace_Segment_Collisions_Should_Block_Repository_Pair(string projectName, string collision)
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var project = workspace.CurrentSolution.Projects.Single(item => item.Name == projectName);
        var changed = project.AddDocument("Legacy.cs", collision).Project.Solution;
        workspace.TryApplyChanges(changed).Should().BeTrue();
        var current = workspace.CurrentSolution.GetDocument(entity.Id)!;
        (await Actions(current)).Should().BeEmpty();
        (await Actions(current, bundles: true)).Should().BeEmpty();
    }

    [Fact]
    public async Task Identical_Concatenated_Context_Records_Should_Preserve_Repository_Destination()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var input = infra.AdditionalDocuments.Single();
        var text = await input.GetTextAsync();
        var changed = infra.Solution.WithAdditionalDocumentText(input.Id, SourceText.From(text + """

            [assembly: DRN.Conventions.Context(("Sample.Infra.Databases.QA." + "QAContext"), Repositories = ("Databases/QA/" + "Repositories"))]
            """));
        workspace.TryApplyChanges(changed).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(entity.Id)!)).Should().ContainSingle();
    }

    [Fact]
    public async Task Contradictory_Context_Destinations_Should_Block_Repository_Generation()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var input = infra.AdditionalDocuments.Single();
        var text = await input.GetTextAsync();
        var changed = infra.Solution.WithAdditionalDocumentText(input.Id, SourceText.From(text + """

            [assembly: DRN.Conventions.Context("Sample.Infra.Databases.QA.QAContext", Repositories = "Other/Repositories")]
            """));
        workspace.TryApplyChanges(changed).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(entity.Id)!)).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("Databases/QA")]
    [DataInlineUnit("Databases/QA/Order")]
    [DataInlineUnit("Databases/QA/Repositories/Order")]
    public async Task Context_Metadata_Should_Not_Redirect_A_Pair_Outside_The_Flat_Repository_Folder(string destination)
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace, destination: false);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var input = infra.AddAdditionalDocument("DrnConventionInputs.g.cs", $$"""
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Context("Sample.Infra.Databases.QA.QAContext", Repositories = "{{destination}}", Reason = "Legacy repository layout")]
            """);
        workspace.TryApplyChanges(input.Project.Solution).Should().BeTrue();
        var current = workspace.CurrentSolution.GetDocument(entity.Id)!;
        (await Actions(current)).Should().BeEmpty();
        (await Actions(current, bundles: true)).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("Storage.Infra")]
    [DataInlineUnit("DRN.Nexus.Infra")]
    public async Task Referencing_Infrastructure_Should_Not_Require_A_Shared_Project_Prefix(string infraName)
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace, infraName: infraName);
        var action = (await Actions(entity)).Should().ContainSingle().Which;
        var changed = await action.GetChangedSolutionAsync();
        var infra = changed.Projects.Single(project => project.Name == infraName);
        var repository = infra.Documents.Single(document => document.Name == "OrderRepository.cs");
        (await repository.GetTextAsync()).ToString().Should().Contain("namespace " + infraName + ".Databases.QA.Repositories;")
            .And.Contain("global::Sample.Domain.QA.Order.OrderEntity");
        changed.GetChanges(workspace.CurrentSolution).GetProjectChanges().Should()
            .OnlyContain(change => !change.GetAddedProjectReferences().Any());
        (await infra.GetCompilationAsync())!.AssertNoCompilerErrors();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Reasoned_Owner_Should_Not_Generate_A_Pair_In_A_Different_Namespace_Owner(bool moveEntity)
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var context = infra.Documents.Single(document => document.Name == "QAContext.cs");
        var contextSource = (await context.GetTextAsync()).ToString();
        var ownership = "[DRN.Framework.SharedKernel.Attributes.SourceKnownSubdomain(\"QA\", Reason = \"Reviewed legacy placement\")]\n";
        var solution = workspace.CurrentSolution;
        if (moveEntity)
        {
            var source = EntitySource.Replace("Sample.Domain.QA.Order", "Sample.Domain.Legacy.Order", StringComparison.Ordinal)
                .Replace("public class Order", ownership + "public class Order", StringComparison.Ordinal);
            solution = solution.WithDocumentText(entity.Id, SourceText.From(source));
            contextSource = contextSource.Replace("Sample.Domain.QA.Order", "Sample.Domain.Legacy.Order", StringComparison.Ordinal);
        }
        else
        {
            contextSource = contextSource.Replace("namespace Sample.Infra.Databases.QA;", "namespace Sample.Infra.Legacy;", StringComparison.Ordinal)
                .Replace("public class QAContext", ownership + "public class QAContext", StringComparison.Ordinal);
            var input = infra.AdditionalDocuments.Single();
            var inputSource = (await input.GetTextAsync()).ToString().Replace("Sample.Infra.Databases.QA.QAContext", "Sample.Infra.Legacy.QAContext", StringComparison.Ordinal);
            solution = solution.WithAdditionalDocumentText(input.Id, SourceText.From(inputSource));
        }
        solution = solution.WithDocumentText(context.Id, SourceText.From(contextSource));
        workspace.TryApplyChanges(solution).Should().BeTrue();
        foreach (var project in workspace.CurrentSolution.Projects)
            (await project.GetCompilationAsync())!.AssertNoCompilerErrors();
        (await Actions(workspace.CurrentSolution.GetDocument(entity.Id)!)).Should().BeEmpty();
    }

    [Fact]
    public async Task EntitySuffixed_Aggregate_Should_Generate_Stemmed_Bundle_Without_Convention_Diagnostics()
    {
        using var workspace = new AdhocWorkspace();
        var contract = ClassificationTestFixture.Compilation("""
            using DRN.Framework.SharedKernel.Domain;
            namespace Sample.Contract.QA.Orders;
            public class OrderDto(SourceKnownEntity? entity = null) : Dto(entity);
            """).WithAssemblyName("Sample.Contract");
        var contractReference = AnalyzerTestCompilation.EmitReference(contract, SourcePath("Sample.Contract/Sample.Contract.dll"), AnalyzerTestCompilation.ReferenceAssemblyOptions);
        var domain = AddDomainProject(workspace, extraReferences: [contractReference]);
        var entity = domain.AddDocument("OrderEntity.cs", """
            namespace Sample.Domain.QA.Order;
            public class OrderEntity : DRN.Framework.SharedKernel.Domain.AggregateRoot
            {
                public override Sample.Contract.QA.Orders.OrderDto ToDto() => new(this);
            }
            """, filePath: SourcePath("Sample.Domain/QA/Order/OrderEntity.cs"));
        workspace.TryApplyChanges(entity.Project.Solution).Should().BeTrue();

        var infra = AddInfraProject(workspace, "Sample.Infra", domain.Id);
        infra = infra.AddDocument("QAContext.cs", """
            namespace Sample.Infra.Databases.QA;
            public sealed class QAContextNpgsqlDbContextOptionsAttribute : DRN.Framework.EntityFramework.Attributes.NpgsqlDbContextOptionsAttribute;
            [QAContextNpgsqlDbContextOptions]
            public class QAContext : DRN.Framework.EntityFramework.Context.DrnContext<QAContext>
            {
                public QAContext() : base(null) { }
                public QAContext(Microsoft.EntityFrameworkCore.DbContextOptions<QAContext> options) : base(options) { }
                public Microsoft.EntityFrameworkCore.DbSet<Sample.Domain.QA.Order.OrderEntity> Orders { get; set; }
            }
            public static class InfraModule
            {
                public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddInfra(
                    this Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                {
                    DRN.Framework.Utils.DependencyInjection.ServiceCollectionExtensions.AddServicesWithAttributes(services);
                    return services;
                }
            }
            """, filePath: SourcePath("Sample.Infra/Databases/QA/QAContext.cs")).Project;
        workspace.TryApplyChanges(infra.Solution).Should().BeTrue();

        var currentEntity = workspace.CurrentSolution.GetDocument(entity.Id)!;
        var text = (await currentEntity.GetTextAsync()).ToString();
        var actions = new List<CodeAction>();
        await new RepositoryPairRefactoringProvider().ComputeRefactoringsAsync(new CodeRefactoringContext(currentEntity,
            new TextSpan(text.IndexOf("OrderEntity :", StringComparison.Ordinal), 0), actions.Add, CancellationToken.None));
        var bundle = actions.Single(action => action.EquivalenceKey!.StartsWith("DrnPersistenceBundle:", StringComparison.Ordinal));
        var changed = await bundle.GetChangedSolutionAsync();
        var changedDomain = changed.Projects.Single(project => project.Name == "Sample.Domain");
        var changedInfra = changed.Projects.Single(project => project.Name == "Sample.Infra");
        changedDomain.Documents.Should().ContainSingle(document => document.Name == "IOrderRepository.cs");
        changedInfra.Documents.Should().ContainSingle(document => document.Name == "OrderRepository.cs");
        changedInfra.Documents.Should().ContainSingle(document => document.Name == "OrderConfig.cs");

        var domainCompilation = (await changedDomain.GetCompilationAsync())!;
        var domainReference = AnalyzerTestCompilation.EmitReference(domainCompilation, SourcePath("Sample.Domain/Sample.Domain.dll"), AnalyzerTestCompilation.ReferenceAssemblyOptions);
        var infraCompilation = (await changedInfra.GetCompilationAsync())!;
        var layeredInfra = infraCompilation.RemoveReferences(infraCompilation.References.OfType<CompilationReference>())
            .AddReferences(domainReference, contractReference);

        var domainInputs = new ProjectDiagnosticRulesTests.RuleFile(Framework.SharedKernel.Analyzers.Conventions.ConventionInputs.FileName, $"""
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Reference("Inventory", Stage = "Complete")]
            [assembly: DRN.Conventions.Reference({SourcePathLiteral("Sample.Contract/Sample.Contract.csproj")}, Stage = "Project", Source = {SourcePathLiteral("Sample.Contract/Sample.Contract.csproj")})]
            [assembly: DRN.Conventions.Reference({SourcePathLiteral("Sample.Contract/Sample.Contract.dll")}, Stage = "Resolved", Project = {SourcePathLiteral("Sample.Contract/Sample.Contract.csproj")})]
            [assembly: DRN.Conventions.Path({SourcePathLiteral("Sample.Domain/QA/Order/OrderEntity.cs")}, LogicalPath = "QA/Order/OrderEntity.cs")]
            [assembly: DRN.Conventions.Path({SourcePathLiteral("Sample.Domain/QA/Order/IOrderRepository.cs")}, LogicalPath = "QA/Order/IOrderRepository.cs")]
            """);
        var infraInputs = new ProjectDiagnosticRulesTests.RuleFile(Framework.SharedKernel.Analyzers.Conventions.ConventionInputs.FileName, $"""
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Reference("Inventory", Stage = "Complete")]
            [assembly: DRN.Conventions.Reference({SourcePathLiteral("Sample.Domain/Sample.Domain.csproj")}, Stage = "Project", Source = {SourcePathLiteral("Sample.Domain/Sample.Domain.csproj")})]
            [assembly: DRN.Conventions.Reference({SourcePathLiteral("Sample.Domain/Sample.Domain.dll")}, Stage = "Resolved", Project = {SourcePathLiteral("Sample.Domain/Sample.Domain.csproj")})]
            [assembly: DRN.Conventions.Path({SourcePathLiteral("Sample.Infra/Databases/QA/QAContext.cs")}, LogicalPath = "Databases/QA/QAContext.cs")]
            [assembly: DRN.Conventions.Path({SourcePathLiteral("Sample.Infra/Databases/QA/Repositories/OrderRepository.cs")}, LogicalPath = "Databases/QA/Repositories/OrderRepository.cs")]
            [assembly: DRN.Conventions.Path({SourcePathLiteral("Sample.Infra/Databases/QA/Configurations/OrderConfig.cs")}, LogicalPath = "Databases/QA/Configurations/OrderConfig.cs")]
            """);
        var analyzer = new Framework.SharedKernel.Analyzers.Conventions.SourceKnownConventionAnalyzer();
        var domainDiagnostics = await AnalyzerTestCompilation.Analyze(domainCompilation, analyzer,
            AnalyzerTestCompilation.ConventionOptions("Sample.Domain", files: domainInputs));
        var infraDiagnostics = await AnalyzerTestCompilation.Analyze(layeredInfra, analyzer,
            AnalyzerTestCompilation.ConventionOptions("Sample.Infra", files: infraInputs));
        domainDiagnostics.Should().BeEmpty();
        infraDiagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(false, "Domain = \"Sample\"", true)]
    [DataInlineUnit(false, "Domain = \"Other\", Reason = \"Other domain\"", false)]
    [DataInlineUnit(true, "", true)]
    [DataInlineUnit(true, "Domain = \"Billing\", Reason = \"Other domain\"", false)]
    public async Task Domain_Subdomain_Attribute_Parity_Should_Support_Project_And_Folders_Layouts(
        bool foldersLayout, string extraArgs, bool offered)
    {
        using var workspace = new AdhocWorkspace();
        var nsSegment = foldersLayout ? "QA.Common" : "QA";
        var pathSegment = foldersLayout ? "QA/Common" : "QA";
        var subdomain = foldersLayout ? "Common" : "QA";
        var attrArgs = extraArgs.Length == 0 ? $"\"{subdomain}\"" : $"\"{subdomain}\", {extraArgs}";

        var domain = AddDomainProject(workspace);
        var entityDoc = domain.AddDocument("OrderEntity.cs", $$"""
            namespace Sample.Domain.{{nsSegment}}.Order;
            [DRN.Framework.SharedKernel.Attributes.SourceKnownSubdomain({{(foldersLayout ? "\"Common\"" : "\"QA\", Domain = \"Sample\"")}})]
            public class OrderEntity : DRN.Framework.SharedKernel.Domain.AggregateRoot { public override DRN.Framework.SharedKernel.Domain.Dto ToDto() => new(this); }
            """, filePath: SourcePath("Sample.Domain", pathSegment, "Order/OrderEntity.cs"));
        workspace.TryApplyChanges(entityDoc.Project.Solution).Should().BeTrue();

        var infra = AddInfraProject(workspace, "Sample.Infra", domain.Id);
        var contextName = foldersLayout ? "CommonContext" : "QAContext";
        infra = infra.AddDocument(contextName + ".cs", $$"""
            namespace Sample.Infra.Databases.{{nsSegment}};
            [DRN.Framework.SharedKernel.Attributes.SourceKnownSubdomain({{attrArgs}})]
            public class {{contextName}} : DRN.Framework.EntityFramework.Context.DrnContext<{{contextName}}>
            {
                public {{contextName}}() : base(null) { }
                public Microsoft.EntityFrameworkCore.DbSet<Sample.Domain.{{nsSegment}}.Order.OrderEntity> Orders { get; set; }
            }
            """, filePath: SourcePath("Sample.Infra", "Databases", pathSegment, contextName + ".cs")).Project;
        var solution = foldersLayout ? infra.Solution.WithFoldersLayout() : infra.Solution;
        workspace.TryApplyChanges(solution).Should().BeTrue();
        var currentEntity = workspace.CurrentSolution.GetDocument(entityDoc.Id)!;
        var actions = await Actions(currentEntity);
        if (offered) actions.Should().ContainSingle();
        else actions.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("Domain = \"Sample\", Subdomain = \"QA\"", true)]
    [DataInlineUnit("Domain = \"Other\", Subdomain = \"QA\", Reason = \"Other domain\"", false)]
    [DataInlineUnit("Domain = \"Sample\"", false)]
    public async Task Context_Input_Domain_Should_Be_Validated_For_Repository_Pair(string extraFields, bool offered)
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace, destination: false);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var input = infra.AddAdditionalDocument("DrnConventionInputs.g.cs", $$"""
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Context("Sample.Infra.Databases.QA.QAContext", Repositories = "Databases/QA/Repositories", {{extraFields}})]
            """, filePath: SourcePath("Sample.Infra/obj/DrnConventionInputs.g.cs"));
        workspace.TryApplyChanges(input.Project.Solution).Should().BeTrue();
        var actions = await Actions(workspace.CurrentSolution.GetDocument(entity.Id)!);
        if (offered) actions.Should().ContainSingle();
        else actions.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("Sample.Infra", true)]
    [DataInlineUnit("Other.Infra", false)]
    public async Task Explicit_Domain_Attribute_On_Entity_Should_Enforce_Cross_Layer_Domain_Match(string infraName, bool offered)
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace, infraName: infraName);
        var source = EntitySource.Replace("public class Order",
            "[DRN.Framework.SharedKernel.Attributes.SourceKnownSubdomain(\"QA\", Domain = \"Sample\")]\npublic class Order",
            StringComparison.Ordinal);
        workspace.TryApplyChanges(entity.WithText(SourceText.From(source)).Project.Solution).Should().BeTrue();
        var actions = await Actions(workspace.CurrentSolution.GetDocument(entity.Id)!);
        if (offered) actions.Should().ContainSingle();
        else actions.Should().BeEmpty();
    }

    [Fact]
    public async Task Errored_SourceKnownSubdomain_Domain_Argument_Should_Decline_Repository_Pair()
    {
        using var workspace = new AdhocWorkspace();
        var entity = CreateDocuments(workspace);
        var source = EntitySource.Replace("public class Order",
            "[DRN.Framework.SharedKernel.Attributes.SourceKnownSubdomain(\"QA\", Domain = MissingConst)]\npublic class Order",
            StringComparison.Ordinal);
        workspace.TryApplyChanges(entity.WithText(SourceText.From(source)).Project.Solution).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(entity.Id)!)).Should().BeEmpty();
    }

    private static Project AddDomainProject(AdhocWorkspace workspace, string name = "Sample.Domain",
        params MetadataReference[] extraReferences)
    {
        var project = workspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(),
                name, name, LanguageNames.CSharp, filePath: SourcePath(name, name + ".csproj")))
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReferences(ClassificationTestFixture.References);
        return extraReferences.Length > 0 ? project.AddMetadataReferences(extraReferences) : project;
    }

    private static Project AddInfraProject(AdhocWorkspace workspace, string name, ProjectId domainProjectId) =>
        workspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(),
                name, name, LanguageNames.CSharp, filePath: SourcePath(name, name + ".csproj")))
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddProjectReference(new ProjectReference(domainProjectId))
            .AddMetadataReferences(ClassificationTestFixture.References)
            .AddMetadataReference(FrameworkReference)
            .AddMetadataReference(UtilsReference);

    private static Document CreateDocuments(AdhocWorkspace workspace, bool membership = true, bool destination = true, bool cqrs = false,
        string contextMembers = "", string infraName = "Sample.Infra")
    {
        var domain = AddDomainProject(workspace);
        var entity = domain.AddDocument("OrderEntity.cs", EntitySource, filePath: SourcePath("Sample.Domain/QA/Order/OrderEntity.cs"));
        workspace.TryApplyChanges(entity.Project.Solution).Should().BeTrue();
        var infra = AddInfraProject(workspace, infraName, domain.Id);
        var contexts = cqrs ? new[] { ("ReadContext", "Databases.QA", "Databases/QA"), ("WriteContext", "Databases.QA", "Databases/QA") }
            : new[] { ("QAContext", "Databases.QA", "Databases/QA") };
        var records = new List<string> { "[assembly: DRN.Conventions.Version(\"1\")]" };
        foreach (var (name, ns, path) in contexts)
        {
            var member = membership ? "public Microsoft.EntityFrameworkCore.DbSet<Sample.Domain.QA.Order.OrderEntity> Orders { get; set; }" : "";
            infra = infra.AddDocument(name + ".cs", $$"""
                namespace {{infraName}}.{{ns}};
                public class {{name}} : DRN.Framework.EntityFramework.Context.DrnContext<{{name}}>
                {
                    public {{name}}() : base(null) { }
                    {{member}}
                    {{contextMembers}}
                }
                """, filePath: SourcePath(infraName, path, name + ".cs")).Project;
            records.Add("[assembly: DRN.Conventions.Context(\"" + infraName + "." + ns + "." + name + "\", Repositories = \"" + path +
                        "/Repositories\"" + (cqrs ? ", Subdomain = \"QA\", Reason = \"CQRS context in QA.\"" : "") + ")]");
        }
        if (destination)
            infra = infra.AddAdditionalDocument("DrnConventionInputs.g.cs", string.Join("\n", records),
                filePath: SourcePath(infraName, "obj/DrnConventionInputs.g.cs")).Project;
        workspace.TryApplyChanges(infra.Solution).Should().BeTrue();
        return workspace.CurrentSolution.GetDocument(entity.Id)!;
    }

    private static async Task<List<CodeAction>> Actions(Document entity, bool bundles = false)
    {
        var actions = new List<CodeAction>();
        var text = (await entity.GetTextAsync()).ToString();
        await new RepositoryPairRefactoringProvider().ComputeRefactoringsAsync(new CodeRefactoringContext(entity,
            new TextSpan(text.IndexOf("OrderEntity :", StringComparison.Ordinal), 0), actions.Add, CancellationToken.None));
        return actions.Where(action => action.EquivalenceKey!.StartsWith("DrnPersistenceBundle:", StringComparison.Ordinal) == bundles).ToList();
    }
}
