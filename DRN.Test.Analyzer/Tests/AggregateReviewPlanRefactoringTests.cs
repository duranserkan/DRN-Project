using System.Diagnostics.CodeAnalysis;
using DRN.Framework.SharedKernel.CodeFixes;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeRefactorings;
using Microsoft.CodeAnalysis.Text;
using static DRN.Test.Analyzer.Tests.AnalyzerTestCompilation;

namespace DRN.Test.Analyzer.Tests;

[SuppressMessage("ReSharper", "AccessToDisposedClosure")]
public sealed class AggregateReviewPlanRefactoringTests
{
    private const string Source = "namespace Sample.Domain.Sales; public class Order : DRN.Framework.SharedKernel.Domain.AggregateRoot { public override DRN.Framework.SharedKernel.Domain.Dto ToDto() => new(this); }";

    [Fact]
    public async Task Missing_Context_Should_Offer_Explicit_Proposed_Context_And_Tracked_Destinations_Only()
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace);
        var action = (await Actions(document, expectAction: true)).Should().ContainSingle().Which;
        action.Title.Should().Contain("plan only").And.Contain("Sample.Infra.Databases.Sales.SalesContext");
        var changed = await action.GetChangedSolutionAsync();
        var delta = changed.GetChanges(workspace.CurrentSolution).GetProjectChanges().Should().ContainSingle().Which;
        delta.GetAddedDocuments().Should().BeEmpty();
        delta.GetChangedDocuments().Should().BeEmpty();
        delta.GetAddedAdditionalDocuments().Should().ContainSingle();
        var plan = changed.Projects.Single(project => project.Name == "Sample.Infra").AdditionalDocuments.Single();
        var content = (await plan.GetTextAsync()).ToString();
        content.Should().Contain("proposed new context, not created").And.Contain("Sales/SalesContext.cs")
            .And.Contain("Databases/Sales/Repositories").And.Contain("Databases/Sales/Configurations")
            .And.Contain("Sales/Migrations").And.Contain("No membership is inferred")
            .And.Contain("Missing identity is unresolved").And.Contain("atomic application is unsupported");
        content.Should().Contain("Conventional destinations need no Context item");
        content.Length.Should().BeLessThan(12000);
        (await changed.GetDocument(document.Id)!.GetTextAsync()).ToString().Should().Be(Source);
        workspace.TryApplyChanges(changed).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(document.Id)!)).Should().BeEmpty();
    }


    [Fact]
    public async Task Technical_Context_Alias_Without_Reason_Should_Not_Be_Inferred()
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace, """
            namespace Sample.Infra.Databases.Sales;
            public class ReadContext : DRN.Framework.EntityFramework.Context.DrnContext<ReadContext>
            { public ReadContext() : base(null) { } }
            """);
        (await Actions(document)).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("SalesDbContext", true)]
    [DataInlineUnit("SalesReadDbContext", false)]
    public async Task Conventional_DbContext_Should_Offer_Aggregate_Review_Plan(string contextName, bool offered)
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace, $$"""
            namespace Sample.Infra.Databases.Sales;
            public class {{contextName}} : DRN.Framework.EntityFramework.Context.DrnContext<{{contextName}}>
            { public {{contextName}}() : base(null) { } }
            """);
        var actions = await Actions(document, expectAction: offered);
        if (!offered)
        {
            actions.Should().BeEmpty();
            return;
        }
        var action = actions.Should().ContainSingle().Which;
        action.Title.Should().Contain("Sample.Infra.Databases.Sales." + contextName);
        var changed = await action.GetChangedSolutionAsync();
        var plan = changed.Projects.Single(project => project.Name == "Sample.Infra").AdditionalDocuments.Single();
        (await plan.GetTextAsync()).ToString().Should()
            .Contain($"Context: Sample.Infra.Databases.Sales.{contextName} (existing, preserve identity and configuration)");
    }

    [Fact]
    public async Task Reasoned_Context_Input_Should_Reject_Retired_Owner_Fields()
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace, """
            namespace Sample.Infra.Databases.Sales;
            public class SalesContext : DRN.Framework.EntityFramework.Context.DrnContext<SalesContext>
            { public SalesContext() : base(null) { } }
            """);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        const string valid = """
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Context("Sample.Infra.Databases.Sales.SalesContext", Reason = "Sales persistence")]
            [assembly: DRN.Conventions.Context(("Sample.Infra.Databases.Sales." + "SalesContext"), Reason = ("Sales " + "persistence"))]
            """;
        var inputs = infra.AddAdditionalDocument("DrnConventionInputs.g.cs", valid);
        workspace.TryApplyChanges(inputs.Project.Solution).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(document.Id)!)).Should().ContainSingle();
        var changed = workspace.CurrentSolution.WithAdditionalDocumentText(inputs.Id,
            SourceText.From(valid.Replace("Reason =", "Subdomain = \"Sales\", Reason =", StringComparison.Ordinal)));
        workspace.TryApplyChanges(changed).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(document.Id)!)).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("namespace Sample.Infra.Databases.Sales.SalesContext { public class Detail; }")]
    [DataInlineUnit("namespace Sample.Infra.Databases { public class Sales; }")]
    public async Task Proposed_Context_Symbol_Collision_Should_Block_Markdown_Plan(string collision)
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var changed = infra.AddDocument("Legacy.cs", collision).Project.Solution;
        workspace.TryApplyChanges(changed).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(document.Id)!)).Should().BeEmpty();
    }

    [Fact]
    public async Task Proposed_Context_Path_Collision_Should_Block_Plan()
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        var solution = infra.AddDocument("collision.cs", "// user content", filePath: SourcePath("Sample.Infra/Databases/Sales/salescontext.cs")).Project.Solution;
        workspace.TryApplyChanges(solution).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(document.Id)!)).Should().BeEmpty();
    }

    [Fact]
    public async Task Nested_Context_Should_Retain_Its_Containing_Type_In_Plan_Identity()
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace, """
            namespace Sample.Infra.Databases.Sales;
            public class Container
            {
                public class SalesContext : DRN.Framework.EntityFramework.Context.DrnContext<SalesContext>
                { public SalesContext() : base(null) { } }
            }
            """);
        var action = (await Actions(document)).Should().ContainSingle().Which;
        action.Title.Should().Contain("Sample.Infra.Databases.Sales.Container.SalesContext");
        var changed = await action.GetChangedSolutionAsync();
        var content = (await changed.Projects.Single(project => project.Name == "Sample.Infra").AdditionalDocuments.Single().GetTextAsync()).ToString();
        content.Should().Contain("Context: Sample.Infra.Databases.Sales.Container.SalesContext (existing, preserve identity and configuration)")
            .And.NotContain("Context: Sample.Infra.Databases.Sales.SalesContext");
    }

    [Fact]
    public async Task Duplicate_Input_Documents_Should_Not_Create_A_Review_Plan_From_Contradictory_Provenance()
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace);
        var solution = document.Project.Solution;
        foreach (var folder in new[] { "first", "second" })
            solution = solution.AddAdditionalDocument(DocumentId.CreateNewId(document.Project.Id), "DrnConventionInputs.g.cs",
                SourceText.From("[assembly: DRN.Conventions.Version(\"1\")]"), filePath: SourcePath("Sample.Domain", folder, "DrnConventionInputs.g.cs"));
        workspace.TryApplyChanges(solution).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(document.Id)!)).Should().BeEmpty();
    }

    [Fact]
    public async Task Explicit_Ownership_Input_Should_Not_Be_Overridden_By_Proposed_Namespace_Owner()
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace);
        var changed = document.Project.Solution.AddAdditionalDocument(DocumentId.CreateNewId(document.Project.Id), "DrnConventionInputs.g.cs",
            SourceText.From("[assembly: DRN.Conventions.Version(\"1\")]\n[assembly: DRN.Conventions.Ownership(\"Sample.Domain.Sales.Order\", Subdomain = \"Billing\")]"));
        workspace.TryApplyChanges(changed).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(document.Id)!)).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("Sales", true)]
    [DataInlineUnit("Billing", false)]
    public async Task Existing_Context_Plan_Should_Check_Every_Part_Logical_Home(string linkedOwner, bool offered)
    {
        using var workspace = new AdhocWorkspace();
        var entity = Create(workspace, """
            namespace Sample.Infra.Databases.Sales;
            public partial class SalesContext : DRN.Framework.EntityFramework.Context.DrnContext<SalesContext>
            { public SalesContext() : base(null) { } }
            """);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        const string partPath = "Sample.Infra/Databases/Sales/SalesContext.More.cs";
        var part = infra.AddDocument("SalesContext.More.cs", "namespace Sample.Infra.Databases.Sales; public partial class SalesContext;",
            filePath: SourcePath(partPath));
        var inputs = part.Project.AddAdditionalDocument("DrnConventionInputs.g.cs", $"""
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Path({SourcePathLiteral(partPath)}, LogicalPath = "Databases/{linkedOwner}/SalesContext.More.cs")]
            """);
        workspace.TryApplyChanges(inputs.Project.Solution).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(entity.Id)!)).Should().HaveCount(offered ? 1 : 0);
    }

    [Fact]
    public async Task Selected_Context_Input_Should_Be_Escaped_In_Review_Plan()
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace, """
            namespace Sample.Infra.Databases.Sales;
            public class SalesContext : DRN.Framework.EntityFramework.Context.DrnContext<SalesContext>
            { public SalesContext() : base(null) { } }
            """);
        var changed = document.Project.Solution.AddAdditionalDocument(DocumentId.CreateNewId(document.Project.Id), "DrnConventionInputs.g.cs",
            SourceText.From("""
                [assembly: DRN.Conventions.Version("1")]
                [assembly: DRN.Conventions.Context("Sample.Infra.Databases.Sales.SalesContext", Reason = "<script>alert(1)</script> [link](https://example.invalid) `code`")]
                """));
        workspace.TryApplyChanges(changed).Should().BeTrue();
        var action = (await Actions(workspace.CurrentSolution.GetDocument(document.Id)!)).Single();
        var result = await action.GetChangedSolutionAsync();
        var text = (await result.Projects.Single(project => project.Name == "Sample.Infra").AdditionalDocuments.Single().GetTextAsync()).ToString();
        text.Should().Contain("&lt;script&gt;").And.Contain("&#91;link&#93;").And.Contain("&#96;code&#96;").And.NotContain("<script>");
    }

    [Theory]
    [DataInlineUnit("Sample.Domain")]
    [DataInlineUnit("Sample.Infra")]
    public async Task Large_Valid_Inventory_Should_Produce_A_Compact_Fingerprinted_Plan(string projectName)
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace);
        var project = workspace.CurrentSolution.Projects.Single(item => item.Name == projectName);
        var inventory = "[assembly: DRN.Conventions.Version(\"1\")]\n[assembly: DRN.Conventions.Reference(\"Inventory\", Stage = \"Complete\")]\n" +
            string.Join("\n", Enumerable.Range(0, 128).Select(index =>
            "[assembly: DRN.Conventions.Reference(\"/references/InventoryOnly" + index + ".dll\", Stage = \"Resolved\")]"));
        inventory.Length.Should().BeGreaterThan(8000).And.BeLessThan(1_048_576);
        var changed = project.Solution.AddAdditionalDocument(DocumentId.CreateNewId(project.Id), "DrnConventionInputs.g.cs", SourceText.From(inventory));
        workspace.TryApplyChanges(changed).Should().BeTrue();
        var action = (await Actions(workspace.CurrentSolution.GetDocument(document.Id)!)).Should().ContainSingle().Which;
        var result = await action.GetChangedSolutionAsync();
        var plan = result.Projects.Single(item => item.Name == "Sample.Infra").AdditionalDocuments.Single(item => item.Name.EndsWith(".aggregate-review.md", StringComparison.Ordinal));
        var text = (await plan.GetTextAsync()).ToString();
        var fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(inventory)));
        text.Should().Contain("Supplied inputs for " + projectName + "; SHA-256 " + fingerprint)
            .And.Contain("records: 130").And.NotContain("InventoryOnly");
        text.Length.Should().BeLessThan(12000);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Inventory_Exceeding_Analyzer_Size_Or_Record_Bound_Should_Decline_Plan(bool exceedCharacters)
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace);
        var inventory = "[assembly: DRN.Conventions.Version(\"1\")]\n" + (exceedCharacters
            ? "// " + new string('x', 1_048_576)
            : string.Concat(Enumerable.Repeat("[assembly: DRN.Conventions.Path(\"x\", LogicalPath = \"x\")]\n", 16_384)));
        var changed = document.Project.Solution.AddAdditionalDocument(DocumentId.CreateNewId(document.Project.Id), "DrnConventionInputs.g.cs", SourceText.From(inventory));
        workspace.TryApplyChanges(changed).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(document.Id)!)).Should().BeEmpty();
    }

    [Fact]
    public async Task Changed_Project_Input_Should_Invalidate_Preview()
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace);
        var action = (await Actions(document)).Single();
        var solution = document.Project.Solution.AddAdditionalDocument(DocumentId.CreateNewId(document.Project.Id), "notes.md", SourceText.From("changed"));
        workspace.TryApplyChanges(solution).Should().BeTrue();
        var changed = await action.GetChangedSolutionAsync();
        changed.Should().BeSameAs(workspace.CurrentSolution);
        changed.Projects.Single(project => project.Name == "Sample.Infra").AdditionalDocuments.Should().BeEmpty();
    }

    [Fact]
    public async Task Cancellation_Should_Not_Add_Plan()
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace);
        var action = (await Actions(document, expectAction: true)).Should().ContainSingle().Which;
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var apply = async () => await action.GetOperationsAsync(cancellation.Token);
        await apply.Should().ThrowAsync<OperationCanceledException>();
        workspace.CurrentSolution.Projects.SelectMany(project => project.AdditionalDocuments).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("Storage.Infra")]
    [DataInlineUnit("DRN.Nexus.Infra")]
    public async Task Referencing_Infrastructure_Should_Use_Its_Own_Namespace_For_Proposed_Context(string infraName)
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace, infraName: infraName);
        var action = (await Actions(document)).Should().ContainSingle().Which;
        action.Title.Should().Contain(infraName + ".Databases.Sales.SalesContext");
        var changed = await action.GetChangedSolutionAsync();
        var plan = changed.Projects.Single(project => project.Name == infraName).AdditionalDocuments.Single();
        (await plan.GetTextAsync()).ToString().Should().Contain("Context: " + infraName + ".Databases.Sales.SalesContext")
            .And.NotContain("Context: Sample.Infra.");
        changed.GetChanges(workspace.CurrentSolution).GetProjectChanges().Should()
            .OnlyContain(change => !change.GetAddedProjectReferences().Any());
    }

    [Fact]
    public async Task Plan_Document_Should_Use_The_Database_Owner_And_Reject_A_Root_Context()
    {
        using var nestedWorkspace = new AdhocWorkspace();
        var nestedDoc = Create(nestedWorkspace);
        var nestedAction = (await Actions(nestedDoc)).Should().ContainSingle().Which;
        var nestedChanged = await nestedAction.GetChangedSolutionAsync();
        nestedChanged.Projects.Single(project => project.Name == "Sample.Infra").AdditionalDocuments.Single()
            .Folders.Should().Equal("Databases", "Sales");

        using var rootWorkspace = new AdhocWorkspace();
        var domain = rootWorkspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(),
                "Sample.Domain", "Sample.Domain", LanguageNames.CSharp, filePath: SourcePath("Sample.Domain/Sample.Domain.csproj")))
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReferences(ClassificationTestFixture.References);
        var document = domain.AddDocument("Order.cs", Source, filePath: SourcePath("Sample.Domain/Sales/Order.cs"));
        rootWorkspace.TryApplyChanges(document.Project.Solution).Should().BeTrue();
        var infra = rootWorkspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(),
                "Sample.Infra", "Sample.Infra", LanguageNames.CSharp, filePath: SourcePath("Sample.Infra/Sample.Infra.csproj")))
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReferences(ClassificationTestFixture.References)
            .AddMetadataReference(AnalyzerTestCompilation.EntityFrameworkReference)
            .AddProjectReference(new ProjectReference(domain.Id))
            .AddDocument("SalesContext.cs", """
                namespace Sample.Infra.Databases.Sales;
                public class SalesContext : DRN.Framework.EntityFramework.Context.DrnContext<SalesContext>
                {
                    public SalesContext() : base(null) { }
                }
                """, filePath: SourcePath("Sample.Infra/SalesContext.cs")).Project;
        rootWorkspace.TryApplyChanges(infra.Solution).Should().BeTrue();
        (await Actions(rootWorkspace.CurrentSolution.GetDocument(document.Id)!)).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("Sample", true)]
    [DataInlineUnit("Other", false)]
    public async Task Producer_Domain_Should_Match_The_Resolved_Aggregate_Owner(string producerDomain, bool offered)
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace);
        var domain = document.Project.AddDocument("AssemblyInfo.cs", $$"""
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.Domain", "{{producerDomain}}")]
            """, filePath: SourcePath("Sample.Domain/Properties/AssemblyInfo.cs")).Project;
        workspace.TryApplyChanges(domain.Solution).Should().BeTrue();
        var current = workspace.CurrentSolution.GetDocument(document.Id)!;
        (await current.Project.GetCompilationAsync())!.AssertNoCompilerErrors();
        (await Actions(current)).Should().HaveCount(offered ? 1 : 0);
    }

    [Fact]
    public async Task Contradictory_Producer_Domains_Should_Decline_Aggregate_Plan()
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace);
        var domain = document.Project.AddDocument("AssemblyInfo.cs", """
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.Domain", "Sample")]
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.Domain", "Other")]
            """, filePath: SourcePath("Sample.Domain/Properties/AssemblyInfo.cs")).Project;
        workspace.TryApplyChanges(domain.Solution).Should().BeTrue();
        var current = workspace.CurrentSolution.GetDocument(document.Id)!;
        (await current.Project.GetCompilationAsync())!.AssertNoCompilerErrors();
        (await Actions(current)).Should().BeEmpty();
    }

    [Fact]
    public async Task Unreferenced_Infrastructure_Should_Not_Be_Proposed_From_A_Matching_Name()
    {
        using var workspace = new AdhocWorkspace();
        (await Actions(Create(workspace, reference: false))).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("Domain = \"Sample\", Subdomain = \"Sales\"")]
    [DataInlineUnit("Domain = \"Other\"")]
    public async Task Context_Input_Domain_Should_Be_Validated_Before_Offering_Plan(string fields)
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace, """
            namespace Sample.Infra.Databases.Sales;
            public class SalesContext : DRN.Framework.EntityFramework.Context.DrnContext<SalesContext>
            { public SalesContext() : base(null) { } }
            """);
        var infra = workspace.CurrentSolution.Projects.Single(project => project.Name == "Sample.Infra");
        const string valid = """
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Context("Sample.Infra.Databases.Sales.SalesContext", Reason = "Reviewed context")]
            """;
        var inputs = infra.AddAdditionalDocument("DrnConventionInputs.g.cs", valid);
        workspace.TryApplyChanges(inputs.Project.Solution).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(document.Id)!)).Should().ContainSingle();
        var changed = workspace.CurrentSolution.WithAdditionalDocumentText(inputs.Id,
            SourceText.From(valid.Replace("Reason =", fields + ", Reason =", StringComparison.Ordinal)));
        workspace.TryApplyChanges(changed).Should().BeTrue();
        (await Actions(workspace.CurrentSolution.GetDocument(document.Id)!)).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(true, "Sample.Domain", "Billing.Infra", "Sample.Domain.Billing.Sales.Orders", "Billing/Sales/Orders/Order.cs", true, "Billing.Infra.Databases.Sales.SalesContext", "Databases/Sales/Repositories")]
    [DataInlineUnit(true, "Sample.Domain", "Other.Infra", "Sample.Domain.Billing.Sales.Orders", "Billing/Sales/Orders/Order.cs", false, "", "")]
    [DataInlineUnit(false, "Billing.Domain", "Sample.Infra", "Billing.Domain.Sales.Orders", "Sales/Orders/Order.cs", true, "Sample.Infra.Databases.Billing.Sales.SalesContext", "Databases/Billing/Sales/Repositories")]
    public async Task Cross_Layout_Solutions_Should_Propose_Target_Layout_Context_And_Reject_Domain_Mismatch(
        bool domainFolders, string domainName, string infraName, string entityNamespace, string entityPath,
        bool offered, string expectedContext, string expectedRepositories)
    {
        using var workspace = new AdhocWorkspace();
        var layoutConfig = SourceText.From("is_global = true\nbuild_property.DrnDomainLayout = Folders\n");
        var domain = workspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(),
                domainName, domainName, LanguageNames.CSharp, filePath: SourcePath(domainName, domainName + ".csproj")))
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReferences(ClassificationTestFixture.References);
        if (domainFolders)
            domain = domain.AddAnalyzerConfigDocument("layout.globalconfig", layoutConfig,
                filePath: SourcePath(domainName, "layout.globalconfig")).Project;
        var document = domain.AddDocument("Order.cs", $$"""
            namespace {{entityNamespace}};
            public class Order : DRN.Framework.SharedKernel.Domain.AggregateRoot { public override DRN.Framework.SharedKernel.Domain.Dto ToDto() => new(this); }
            """, filePath: SourcePath(domainName, entityPath));
        workspace.TryApplyChanges(document.Project.Solution).Should().BeTrue();

        var infra = workspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(),
                infraName, infraName, LanguageNames.CSharp, filePath: SourcePath(infraName, infraName + ".csproj")))
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReferences(ClassificationTestFixture.References)
            .AddMetadataReference(AnalyzerTestCompilation.EntityFrameworkReference)
            .AddProjectReference(new ProjectReference(domain.Id));
        if (!domainFolders)
            infra = infra.AddAnalyzerConfigDocument("layout.globalconfig", layoutConfig,
                filePath: SourcePath(infraName, "layout.globalconfig")).Project;
        workspace.TryApplyChanges(infra.Solution).Should().BeTrue();

        var actions = await Actions(workspace.CurrentSolution.GetDocument(document.Id)!);
        if (!offered)
        {
            actions.Should().BeEmpty();
            return;
        }
        var action = actions.Should().ContainSingle().Which;
        action.Title.Should().Contain(expectedContext);
        var changed = await action.GetChangedSolutionAsync();
        var plan = changed.Projects.Single(project => project.Name == infraName).AdditionalDocuments.Single();
        var content = (await plan.GetTextAsync()).ToString();
        content.Should().Contain("Context: " + expectedContext).And.Contain("Proposed repository destination: " + expectedRepositories);
    }

    [Theory]
    [DataInlineUnit("More.g.cs", true)]
    [DataInlineUnit("More.cs", false)]
    public async Task Generated_Entity_Partials_Should_Not_Block_Aggregate_Review_Plan(string partFile, bool offered)
    {
        using var workspace = new AdhocWorkspace();
        var document = Create(workspace);
        var partialSource = Source.Replace("public class Order", "public partial class Order", StringComparison.Ordinal);
        var updated = document.WithText(SourceText.From(partialSource)).Project
            .AddDocument(partFile, "namespace Sample.Domain.Sales; public partial class Order;",
                filePath: SourcePath("Sample.Domain/Generated/" + partFile));
        workspace.TryApplyChanges(updated.Project.Solution).Should().BeTrue();
        var current = workspace.CurrentSolution.GetDocument(document.Id)!;
        var actions = await Actions(current, expectAction: offered);
        if (!offered)
        {
            actions.Should().BeEmpty();
            return;
        }
        var changed = await actions.Should().ContainSingle().Which.GetChangedSolutionAsync();
        var content = (await changed.Projects.Single(project => project.Name == "Sample.Infra").AdditionalDocuments.Single().GetTextAsync()).ToString();
        content.Should().Contain("Order.cs").And.NotContain(partFile);
        content.Should().Contain("Entity fingerprints cover handwritten declarations only.")
            .And.Contain("Recheck any generated entity members before implementation.");
    }

    private static Document Create(AdhocWorkspace workspace, string contexts = "", string infraName = "Sample.Infra", bool reference = true)
    {
        var domain = workspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(),
                "Sample.Domain", "Sample.Domain", LanguageNames.CSharp, filePath: SourcePath("Sample.Domain/Sample.Domain.csproj")))
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReferences(ClassificationTestFixture.References);
        var document = domain.AddDocument("Order.cs", Source, filePath: SourcePath("Sample.Domain/Sales/Order.cs"));
        workspace.TryApplyChanges(document.Project.Solution).Should().BeTrue();
        var infra = workspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(),
                infraName, infraName, LanguageNames.CSharp, filePath: SourcePath(infraName, infraName + ".csproj")))
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .AddMetadataReferences(ClassificationTestFixture.References)
            .AddMetadataReference(AnalyzerTestCompilation.EntityFrameworkReference);
        if (reference) infra = infra.AddProjectReference(new ProjectReference(domain.Id));
        if (contexts.Length > 0) infra = infra.AddDocument("Contexts.cs", contexts, filePath: SourcePath(infraName, "Databases/Sales/Contexts.cs")).Project;
        workspace.TryApplyChanges(infra.Solution).Should().BeTrue();
        return workspace.CurrentSolution.GetDocument(document.Id)!;
    }

    private static async Task<List<CodeAction>> Actions(Document document, bool expectAction = false)
    {
        var source = (await document.GetTextAsync()).ToString();
        var start = source.IndexOf("Order :", StringComparison.Ordinal);
        var snapshot = document.Project.Solution;
        var evidence = new List<string>();
        if (expectAction)
        {
            start.Should().BeGreaterThanOrEqualTo(0, "the fixture must select the Order identifier");
            snapshot.Workspace.CanApplyChange(ApplyChangesKind.AddAdditionalDocument).Should().BeTrue(
                "the review plan requires additional-document support");
            snapshot.Should().BeSameAs(snapshot.Workspace.CurrentSolution, "the preview must use the current solution");
            document.GetLinkedDocumentIds().Should().BeEmpty("the selected source must not be linked");
            foreach (var project in snapshot.Projects)
            {
                project.FilePath.Should().NotBeNullOrEmpty("project {0} needs a path to locate plan destinations", project.Name);
                var compilation = await project.GetCompilationAsync();
                compilation.Should().NotBeNull("project {0} must support compilation", project.Name);
                compilation.GetDiagnostics().Where(item => item.Severity == DiagnosticSeverity.Error)
                    .Should().BeEmpty("project {0} must compile before a plan can be offered", project.Name);
                var requiredType = project.Id == document.Project.Id
                    ? "DRN.Framework.SharedKernel.Domain.AggregateRoot"
                    : "DRN.Framework.EntityFramework.Context.IDrnContext";
                compilation.GetTypeByMetadataName(requiredType).Should().NotBeNull(
                    "project {0} must resolve {1} unambiguously", project.Name, requiredType);
                project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue("build_property.RootNamespace", out var rootNamespace);
                evidence.Add($"Project={project.Name}; Path={project.FilePath}; RootNamespace={rootNamespace ?? "<unset>"}; " +
                    $"ReferencesDomain={project.ProjectReferences.Any(reference => reference.ProjectId == document.Project.Id)}; " +
                    $"AdditionalFiles={string.Join(", ", project.AdditionalDocuments.Select(item => item.Name))}");
            }
        }
        var actions = new List<CodeAction>();
        await new AggregateReviewPlanRefactoringProvider().ComputeRefactoringsAsync(new CodeRefactoringContext(document,
            new TextSpan(start, "Order".Length), actions.Add, CancellationToken.None));
        if (expectAction)
        {
            snapshot.Should().BeSameAs(snapshot.Workspace.CurrentSolution, "the workspace must remain unchanged during discovery");
            actions.Should().NotBeEmpty("the valid fixture should offer a plan. Source={0}; Selection={1}; {2}",
                document.FilePath, start, string.Join(Environment.NewLine, evidence));
        }
        return actions;
    }
}
