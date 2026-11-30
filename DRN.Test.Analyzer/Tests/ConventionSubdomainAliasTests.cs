using DRN.Framework.SharedKernel.Analyzers.Conventions;
using static DRN.Test.Analyzer.Tests.ClassificationTestFixture;

namespace DRN.Test.Analyzer.Tests;

public sealed class ConventionSubdomainAliasTests
{
    private const string Alias = """[assembly: DRN.Conventions.SubdomainAlias("Dispatch", Subdomain = "Shipments")]""";

    [Theory]
    [DataInlineUnit("Legacy.Dispatch", "Shipments")]
    [DataInlineUnit("Dispatch", "Sales.Shipments")]
    [DataInlineUnit("Dispatch", "Dispatch")]
    public async Task Invalid_Aliases_Report_The_Input_Without_Enforcing_Placement(string alias, string target)
    {
        var mapping = $"""[assembly: DRN.Conventions.SubdomainAlias("{alias}", Subdomain = "{target}")]""";
        var compilation = Compilation("namespace Sample.Contract.Dispatch; internal record Booking;");
        var issue = (await AnalyzeContracts(compilation, mapping, ("Models.cs", "Dispatch/Models.cs"))).Should().ContainSingle().Which;
        issue.Id.Should().Be("DRNCONVENTIONINPUT001");
        issue.Location.GetLineSpan().Path.Should().Be(ConventionInputs.FileName);
        issue.GetMessage().Should().Contain($"'{alias}'").And.Contain("invalid subdomain alias");
    }

    [Theory]
    [DataInlineUnit("Orders", false)]
    [DataInlineUnit("Dispatch", true)]
    public async Task Only_Aliases_With_A_Direct_Canonical_Target_Apply(string finalTarget, bool cycle)
    {
        var mappings = Alias + $"""[assembly: DRN.Conventions.SubdomainAlias("Shipments", Subdomain = "{finalTarget}")]""";
        var compilation = Compilation("namespace Sample.Contract.Dispatch; internal record First;", "First.cs").AddSyntaxTrees(
            CSharpSyntaxTree.ParseText("namespace Sample.Contract.Shipments; internal record Second;", path: "Second.cs"));
        var diagnostics = await AnalyzeContracts(compilation, mappings, ("First.cs", "Dispatch/First.cs"), ("Second.cs", "Shipments/Second.cs"));
        var issues = diagnostics.Where(d => d.Id == "DRNCONVENTIONINPUT001").ToArray();
        issues.Should().HaveCount(cycle ? 2 : 1);
        issues.Should().OnlyContain(d => d.Location.GetLineSpan().Path == ConventionInputs.FileName);
        var messages = issues.Select(d => d.GetMessage()).ToArray();
        messages.Should().ContainSingle(message => message.Contains("'Dispatch'"));
        var placements = diagnostics.Where(d => d.Id == "DRNSTRUCTURE009").Select(AnalyzerTestCompilation.LocationText);
        if (cycle)
        {
            messages.Should().ContainSingle(message => message.Contains("'Shipments'"));
            placements.Should().BeEmpty();
        }
        else placements.Should().Equal("Second");
    }

    [Theory]
    [DataInlineUnit("Dispatch/Intake/Booking.cs", "Sample.Contract.Shipments.Intake", "folder 'Dispatch' should be 'Shipments'")]
    [DataInlineUnit("Shipments/Intake/Booking.cs", "Sample.Contract.Dispatch.Intake", "namespace 'Dispatch' should be 'Shipments'")]
    [DataInlineUnit("Dispatch/Intake/Booking.cs", "Sample.Contract.Dispatch.Intake", "folder 'Dispatch' should be 'Shipments' and namespace 'Dispatch' should be 'Shipments'")]
    [DataInlineUnit("", "Sample.Contract.Dispatch.Intake", "namespace 'Dispatch' should be 'Shipments'")]
    public async Task First_Request_Reports_Exactly_One_Warning_At_Its_Name(string path, string ns, string expected)
    {
        var compilation = Compilation($"namespace {ns}; internal record BookShipmentRequest;", "Booking.cs");
        var diagnostics = await AnalyzeContracts(compilation, Alias, path.Length == 0 ? [] : [("Booking.cs", path)]);
        var diagnostic = diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("DRNSTRUCTURE009");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Warning);
        AnalyzerTestCompilation.LocationText(diagnostic).Should().Be("BookShipmentRequest");
        diagnostic.GetMessage().Should().Be($"Type 'BookShipmentRequest' uses a noncanonical subdomain. Its {expected}.");
    }

    [Fact]
    public async Task Plural_Subdomain_Accepts_The_Entity_Group_Dto_And_Preserves_Message_Placement()
    {
        var compilation = Compilation("""
            namespace Sample.Contract.Shipments.Shipment;
            public class ShipmentDto : DRN.Framework.SharedKernel.Domain.Dto;
            public record DispatchNote;
            """, "Projection.cs").AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            namespace Sample.Contract.Shipments.Intake;
            public record BookShipmentRequest;
            public record ShipmentTrackingResponse;
            """, path: "Messages.cs"));
        var diagnostics = await AnalyzeContracts(compilation, Alias, ("Projection.cs", "Shipments/Shipment/ShipmentDto.cs"),
            ("Messages.cs", "Shipments/Intake/Messages.cs"));
        var diagnostic = diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("DRNDTO004");
        AnalyzerTestCompilation.LocationText(diagnostic).Should().Be("ShipmentTrackingResponse");
    }

    [Fact]
    public async Task A_Request_Under_An_Alias_Is_Owned_By_The_Dto_In_The_Canonical_Subdomain()
    {
        var compilation = Compilation("namespace Sample.Contract.Shipments.Parcel; public class ParcelDto : DRN.Framework.SharedKernel.Domain.Dto;",
            "Projection.cs").AddSyntaxTrees(CSharpSyntaxTree.ParseText(
            "namespace Sample.Contract.Dispatch; public record CreateParcelRequest;", path: "Messages.cs"));
        var diagnostics = await AnalyzeContracts(compilation, Alias, ("Projection.cs", "Shipments/Parcel/Projection.cs"),
            ("Messages.cs", "Dispatch/Messages.cs"));
        diagnostics.Select(d => d.Id).Should().BeEquivalentTo("DRNSTRUCTURE009", "DRNDTO004");
        diagnostics.Single(d => d.Id == "DRNDTO004").GetMessage().Should()
            .Be("Place 'CreateParcelRequest' in 'Shipments/Parcel' with namespace 'Sample.Contract.Shipments.Parcel' alongside its entity DTO.");
    }

    [Theory]
    [DataInlineUnit("Dispatch", "Dispatch", true)]
    [DataInlineUnit("Dispatch", "Shipments", true)]
    [DataInlineUnit("Shipments", "Dispatch", true)]
    [DataInlineUnit("Shipments", "Shipments", false)]
    public async Task Message_Placement_Resumes_At_The_Canonical_Dto_Destination(string dtoNamespace, string dtoFolder, bool deferred)
    {
        var compilation = Compilation(
            $"namespace Sample.Contract.{dtoNamespace}.ParcelBatch; public class ParcelBatchDto : DRN.Framework.SharedKernel.Domain.Dto;",
            "Batch.cs").AddSyntaxTrees(
            CSharpSyntaxTree.ParseText("namespace Sample.Contract.Shipments.Parcel; public class ParcelDto : DRN.Framework.SharedKernel.Domain.Dto;", path: "Parcel.cs"),
            CSharpSyntaxTree.ParseText("namespace Sample.Contract.Shipments.ParcelBatch; public record CreateParcelBatchRequest;", path: "Request.cs"),
            CSharpSyntaxTree.ParseText("namespace Sample.Contract.Shipments; internal record WindowResponse;", path: "Response.cs"));
        var mapping = $"""[assembly: DRN.Conventions.ContractMessage("Sample.Contract.Shipments.WindowResponse", Dto = "Sample.Contract.{dtoNamespace}.ParcelBatch.ParcelBatchDto")]""";
        var diagnostics = await AnalyzeContracts(compilation, Alias + "\n" + mapping, ("Batch.cs", dtoFolder + "/ParcelBatch/Batch.cs"),
            ("Parcel.cs", "Shipments/Parcel/Parcel.cs"), ("Request.cs", "Shipments/ParcelBatch/Request.cs"),
            ("Response.cs", "Shipments/Response.cs"));

        diagnostics.Should().NotContain(d => d.Id == "DRNCONVENTIONINPUT001" || d.Id == "AD0001");
        var aliases = diagnostics.Where(d => d.Id == "DRNSTRUCTURE009").Select(AnalyzerTestCompilation.LocationText);
        var placements = diagnostics.Where(d => d.Id == "DRNDTO004").Select(AnalyzerTestCompilation.LocationText);
        if (deferred)
        {
            aliases.Should().Equal("ParcelBatchDto");
            placements.Should().BeEmpty();
        }
        else
        {
            aliases.Should().BeEmpty();
            placements.Should().Equal("WindowResponse");
        }
    }

    [Fact]
    public async Task Same_Stem_Dtos_In_One_Folder_Keep_Their_Message_Destination()
    {
        var compilation = Compilation("""
            namespace Sample.Contract.Sales.Order;
            public class OrderDto : DRN.Framework.SharedKernel.Domain.Dto;
            public record OrderResponse;
            """, "Order.cs").AddSyntaxTrees(
            CSharpSyntaxTree.ParseText("namespace Sample.Contract.Sales.Order; public class OrderDto<T> : DRN.Framework.SharedKernel.Domain.Dto;", path: "Generic.cs"),
            CSharpSyntaxTree.ParseText("namespace Sample.Contract.Sales; public record OrderRequest;", path: "Request.cs"));
        var diagnostics = await AnalyzeContracts(compilation, "", ("Order.cs", "Sales/Order/Order.cs"),
            ("Generic.cs", "Sales/Order/Generic.cs"), ("Request.cs", "Sales/Request.cs"));
        var diagnostic = diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("DRNDTO004");
        AnalyzerTestCompilation.LocationText(diagnostic).Should().Be("OrderRequest");
        diagnostic.GetMessage().Should().Contain("'Sales/Order'").And.Contain("'Sample.Contract.Sales.Order'");
    }

    [Fact]
    public async Task An_Exact_Mapping_Resolves_An_Ambiguous_Dto_And_Shared_Messages_Can_Stay_At_Subdomain_Scope()
    {
        const string mappings = """
            [assembly: DRN.Conventions.ContractMessage("Sample.Contract.Shipments.GetParcelRequest", Dto = "Sample.Contract.Shipments.Parcel.ParcelDto")]
            [assembly: DRN.Conventions.ContractMessage("Sample.Contract.Shipments.GetCrateResponse", Shared = "true")]
            """;
        var compilation = Compilation("""
            namespace Sample.Contract.Shipments;
            public record GetParcelRequest;
            public record GetParcelResponse;
            public record GetCrateResponse;
            public record WeeklyOverviewResponse;
            """, "Messages.cs").AddSyntaxTrees(
            CSharpSyntaxTree.ParseText("namespace Sample.Contract.Shipments.Parcel; public class ParcelDto : DRN.Framework.SharedKernel.Domain.Dto;", path: "Parcel.cs"),
            CSharpSyntaxTree.ParseText("namespace Sample.Contract.Shipments.Crate; public class CrateDto : DRN.Framework.SharedKernel.Domain.Dto;", path: "Crate.cs"),
            CSharpSyntaxTree.ParseText("namespace Sample.Contract.Shipments.Archive; public class ParcelDto : DRN.Framework.SharedKernel.Domain.Dto;", path: "Archive.cs"));
        var diagnostics = await AnalyzeContracts(compilation, mappings, ("Messages.cs", "Shipments/Messages.cs"),
            ("Parcel.cs", "Shipments/Parcel/Parcel.cs"), ("Crate.cs", "Shipments/Crate/Crate.cs"),
            ("Archive.cs", "Shipments/Archive/Archive.cs"));
        diagnostics.Select(d => d.Id).Should().BeEquivalentTo("DRNDTO004", "DRNDTO002");
        var message = diagnostics.Single(d => d.Id == "DRNDTO004");
        AnalyzerTestCompilation.LocationText(message).Should().Be("GetParcelRequest");
        message.GetMessage().Should().Contain("'Shipments/Parcel'").And.Contain("'Sample.Contract.Shipments.Parcel'");
    }

    [Theory]
    [DataInlineUnit("Shipments/Parcel", "Shipments.Parcel", false)]
    [DataInlineUnit("Shipments", "Shipments.Parcel", true)]
    [DataInlineUnit("Shipments/Parcel", "Shipments", true)]
    public async Task Mapped_Responses_Follow_The_Logical_Dto_Folder_And_Namespace(string folder, string ns, bool misplaced)
    {
        var compilation = Compilation("namespace Sample.Contract.Shipments.Parcel; public class ParcelDto : DRN.Framework.SharedKernel.Domain.Dto;",
            "Projection.cs").AddSyntaxTrees(CSharpSyntaxTree.ParseText(
            $"namespace Sample.Contract.{ns}; internal record ReleaseWindowResponse;", path: "Messages.cs"));
        var mapping = $"""[assembly: DRN.Conventions.ContractMessage("Sample.Contract.{ns}.ReleaseWindowResponse", Dto = "Sample.Contract.Shipments.Parcel.ParcelDto")]""";
        var diagnostics = await AnalyzeContracts(compilation, mapping, ("Projection.cs", "Shipments/Parcel/Projection.cs"),
            ("Messages.cs", folder + "/Messages.cs"));
        if (misplaced) diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNDTO004");
        else diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("Dto = \"Sample.Contract.Shipments.MissingDto\"")]
    [DataInlineUnit("Dto = \"Sample.Contract.Shipments.LabelDto\"")]
    [DataInlineUnit("Dto = \"Sample.Contract.Shipments.Parcel.ParcelDto\", Shared = \"true\"")]
    [DataInlineUnit("Shared = \"false\"")]
    public async Task Invalid_Ownership_Reports_The_Mapping_And_Does_Not_Guess(string fields)
    {
        var compilation = Compilation("namespace Sample.Contract.Shipments.Parcel; public class ParcelDto : DRN.Framework.SharedKernel.Domain.Dto;",
            "Projection.cs").AddSyntaxTrees(CSharpSyntaxTree.ParseText(
            "namespace Sample.Contract.Shipments; public record GetParcelRequest; public record LabelDto;", path: "Messages.cs"));
        var mapping = $"""[assembly: DRN.Conventions.ContractMessage("Sample.Contract.Shipments.GetParcelRequest", {fields})]""";
        var diagnostics = await AnalyzeContracts(compilation, mapping, ("Projection.cs", "Shipments/Parcel/Projection.cs"),
            ("Messages.cs", "Shipments/Messages.cs"));
        var issue = diagnostics.Should().ContainSingle().Which;
        issue.Id.Should().Be("DRNCONVENTIONINPUT001");
        issue.GetMessage().Should().Contain("GetParcelRequest");
    }

    [Fact]
    public async Task Message_Mappings_Require_A_Handwritten_Request_Or_Response_In_The_Local_Contract_Role()
    {
        const string role = """[assembly: DRN.Conventions.Role("Utils", NamespacePrefix = "Sample.Contract.Embedded", LogicalPathPrefix = "Embedded", Reason = "Embedded utility types")]""";
        string[] invalidTargets = ["Sample.Contract.Shipments.MissingRequest", "Sample.Contract.Shipments.Label",
            "Sample.Contract.Embedded.InternalRequest", "Sample.Contract.Shipments.GeneratedResponse", "External.Contract.TrackingRequest"];
        var mappings = invalidTargets.Append("Sample.Contract.Shipments.BookingRequest")
            .Select(name => $"""[assembly: DRN.Conventions.ContractMessage("{name}", Shared = "true")]""");
        var reference = AnalyzerTestCompilation.EmitReference(Compilation("namespace External.Contract; public record TrackingRequest;")
            .WithAssemblyName("TrackingModels"));
        var compilation = Compilation("namespace Sample.Contract.Shipments; public record Label; public record BookingRequest;")
            .AddReferences(reference).AddSyntaxTrees(
                CSharpSyntaxTree.ParseText("namespace Sample.Contract.Embedded; internal record InternalRequest;", path: "Embedded.cs"),
                CSharpSyntaxTree.ParseText("namespace Sample.Contract.Shipments; public record GeneratedResponse;", path: "Message.g.cs"));
        var diagnostics = await AnalyzeContracts(compilation, role + "\n" + string.Join("\n", mappings),
            ("Models.cs", "Shipments/Models.cs"), ("Embedded.cs", "Embedded/InternalRequest.cs"));
        diagnostics.Should().NotContain(d => d.Id == "AD0001");
        var issues = diagnostics.Where(d => d.Id == "DRNCONVENTIONINPUT001").ToArray();
        issues.Should().HaveCount(invalidTargets.Length);
        issues.Should().OnlyContain(d => d.Location.GetLineSpan().Path == ConventionInputs.FileName);
        var messages = issues.Select(d => d.GetMessage()).ToArray();
        messages.Should().OnlyContain(message => message.Contains("unknown contract message"));
        foreach (var target in invalidTargets)
            messages.Should().ContainSingle(message => message.Contains($"'{target}'"));
    }

    [Fact]
    public async Task Exact_Message_Mapping_Uses_A_Root_Dto_While_Reporting_Its_Own_Placement()
    {
        const string mapping = """[assembly: DRN.Conventions.ContractMessage("Sample.Contract.Shipments.ReleaseWindowRequest", Dto = "Sample.Contract.ParcelDto")]""";
        var compilation = Compilation("namespace Sample.Contract; public class ParcelDto : DRN.Framework.SharedKernel.Domain.Dto;",
            "Projection.cs").AddSyntaxTrees(CSharpSyntaxTree.ParseText(
            "namespace Sample.Contract.Shipments; internal record ReleaseWindowRequest;", path: "Request.cs"));
        var diagnostics = await AnalyzeContracts(compilation, mapping, ("Projection.cs", "Legacy/Projection.cs"),
            ("Request.cs", "Shipments/Request.cs"));
        diagnostics.Select(d => d.Id).Should().BeEquivalentTo("DRNSTRUCTURE001", "DRNDTO002", "DRNDTO004");
        var placement = diagnostics.Single(d => d.Id == "DRNSTRUCTURE001");
        AnalyzerTestCompilation.LocationText(placement).Should().Be("ParcelDto");
        placement.GetMessage().Should().Contain("'Sample.Contract.Legacy'");
        AnalyzerTestCompilation.LocationText(diagnostics.Single(d => d.Id == "DRNDTO002")).Should().Be("ParcelDto");
        var message = diagnostics.Single(d => d.Id == "DRNDTO004");
        AnalyzerTestCompilation.LocationText(message).Should().Be("ReleaseWindowRequest");
        message.GetMessage().Should().Contain("'Legacy'").And.Contain("'Sample.Contract'");
    }

    [Fact]
    public async Task An_Unavailable_Dto_Path_Still_Enforces_Its_Namespace()
    {
        var compilation = Compilation("namespace Sample.Contract.Shipments.Parcel; public class ParcelDto : DRN.Framework.SharedKernel.Domain.Dto;",
            "Projection.cs").AddSyntaxTrees(CSharpSyntaxTree.ParseText(
            "namespace Sample.Contract.Shipments; public record CreateParcelRequest;", path: "Messages.cs"));
        var diagnostics = await AnalyzeContracts(compilation, "", ("Messages.cs", "Shipments/Messages.cs"));
        var diagnostic = diagnostics.Where(d => d.Id == "DRNDTO004").Should().ContainSingle().Which;
        diagnostic.GetMessage().Should().Contain("'<unknown>'").And.Contain("'Sample.Contract.Shipments.Parcel'");
    }

    [Fact]
    public async Task A_Dto_Split_Across_Folders_Enforces_Only_Its_Namespace_For_Messages()
    {
        var compilation = Compilation("namespace Sample.Contract.Shipments.Parcel; public partial class ParcelDto : DRN.Framework.SharedKernel.Domain.Dto;",
            "Parcel.cs").AddSyntaxTrees(
            CSharpSyntaxTree.ParseText("namespace Sample.Contract.Shipments.Parcel; public partial class ParcelDto;", path: "Other.cs"),
            CSharpSyntaxTree.ParseText("namespace Sample.Contract.Shipments.Parcel; public record ParcelRequest;", path: "Request.cs"),
            CSharpSyntaxTree.ParseText("namespace Sample.Contract.Shipments; public record ParcelResponse;", path: "Response.cs"));
        var diagnostics = await AnalyzeContracts(compilation, "", ("Parcel.cs", "Shipments/Parcel/Parcel.cs"),
            ("Other.cs", "Shipments/Archive/Other.cs"), ("Request.cs", "Shipments/Intake/Request.cs"), ("Response.cs", "Shipments/Response.cs"));
        diagnostics.Should().NotContain(d => d.Id == "DRNCONVENTIONINPUT001" || d.Id == "AD0001");
        var issue = diagnostics.Where(d => d.Id == "DRNDTO004").Should().ContainSingle().Which;
        AnalyzerTestCompilation.LocationText(issue).Should().Be("ParcelResponse");
        issue.GetMessage().Should().Contain("'<unknown>'").And.Contain("'Sample.Contract.Shipments.Parcel'");
    }

    [Fact]
    public async Task Block_Namespaces_And_Partials_Report_Each_Handwritten_Declaration()
    {
        var compilation = Compilation("""
            namespace Sample { namespace Contract.Dispatch {
                internal partial class Manifest { private enum Stage { Booked = 1 } }
                internal delegate void Observer();
            } }
            """, "First.cs").AddSyntaxTrees(
            CSharpSyntaxTree.ParseText("namespace Sample.Contract.Dispatch; internal partial class Manifest;", path: "Second.cs"),
            CSharpSyntaxTree.ParseText("// <auto-generated/>\nnamespace Sample.Contract.Dispatch; internal partial class Manifest;", path: "Generated.cs"));
        var diagnostics = await AnalyzeContracts(compilation, Alias);
        diagnostics.Should().OnlyContain(d => d.Id == "DRNSTRUCTURE009");
        (string File, string Type)[] expected =
            [("First.cs", "Manifest"), ("First.cs", "Stage"), ("First.cs", "Observer"), ("Second.cs", "Manifest")];
        diagnostics.Select(d => (d.Location.SourceTree!.FilePath, AnalyzerTestCompilation.LocationText(d)))
            .Should().BeEquivalentTo(expected);
    }

    [Theory]
    [DataInlineUnit("Shipments/Dispatch/Models.cs", "Sample.Contract.Shipments.Dispatch")]
    [DataInlineUnit("DispatchNotes/Models.cs", "Sample.Contract.DispatchNotes")]
    [DataInlineUnit("Other/Models.cs", "Sample.Contracts.Dispatch")]
    [DataInlineUnit("Other/Models.cs", "Other.Sample.Contract.Dispatch")]
    public async Task Only_Exact_Root_Segments_Are_Aliases(string path, string ns)
    {
        var compilation = Compilation($"namespace {ns}; internal record DispatchNote;");
        (await AnalyzeContracts(compilation, Alias, ("Models.cs", path))).Should().BeEmpty();
    }

    [Fact]
    public async Task Alias_Requires_An_Explicit_Mapping()
    {
        var compilation = Compilation("namespace Sample.Contract.Dispatch; internal record DispatchNote;");
        (await AnalyzeContracts(compilation, "", ("Models.cs", "Dispatch/Models.cs"))).Should().BeEmpty();
    }

    [Fact]
    public async Task An_Unrecognized_Layout_Reports_The_Input_Error_Without_Guessing_The_Subdomain()
    {
        var compilation = Compilation("namespace Sample.Contract.Dispatch.Shipments; internal record Manifest;")
            .WithAssemblyName("Sample.Contract");
        var file = Inputs(Alias, [("Models.cs", "Dispatch/Shipments/Models.cs")]);
        var options = new AnalyzerOptions([file],
            AnalyzerTestCompilation.ConventionOptionsWithProperties("Sample.Contract", ("DrnDomainLayout", "Folder")));
        var diagnostics = await AnalyzerTestCompilation.Analyze(compilation, new SourceKnownConventionAnalyzer(), options);
        var diagnostic = diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("DRNCONVENTIONINPUT001");
        diagnostic.GetMessage().Should().Contain("DrnDomainLayout");
    }

    [Fact]
    public async Task Folders_Layout_Checks_The_Subdomain_Below_The_Domain()
    {
        var compilation = Compilation("""
            namespace Sample.Contract.Dispatch.Shipments { internal class Valid; }
            namespace Sample.Contract.Sales.Dispatch { internal class Misplaced; }
            """).WithAssemblyName("Sample.Contract");
        var file = Inputs(Alias, [("Models.cs", "Dispatch/Shipments/Models.cs")]);
        var options = new AnalyzerOptions([file],
            AnalyzerTestCompilation.ConventionOptionsWithProperties("Sample.Contract", ("DrnDomainLayout", "Folders")));
        var diagnostics = await AnalyzerTestCompilation.Analyze(compilation, new SourceKnownConventionAnalyzer(), options);
        var diagnostic = diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("DRNSTRUCTURE009");
        AnalyzerTestCompilation.LocationText(diagnostic).Should().Be("Misplaced");
        diagnostic.GetMessage().Should().Contain("namespace 'Dispatch'").And.NotContain("folder");
    }

    [Theory]
    [DataInlineUnit("Domain", "Dispatch/Parcel", "Shipments.Parcel", true, false)]
    [DataInlineUnit("Domain", "Shipments/Dispatch", "Shipments.Dispatch", false, false)]
    [DataInlineUnit("Application", "Services/Shipments", "Services.Dispatch", false, true)]
    [DataInlineUnit("Application", "Services/Dispatch/Booking", "Services.Shipments.Booking", true, false)]
    [DataInlineUnit("Application", "Services/Shipments/Dispatch", "Services.Shipments.Dispatch", false, false)]
    [DataInlineUnit("Infra", "Databases/Dispatch/Repositories", "Databases.Dispatch.Repositories", true, true)]
    [DataInlineUnit("Infra", "Databases/Shipments/Repositories/Dispatch", "Databases.Shipments.Repositories.Dispatch", false, false)]
    [DataInlineUnit("Hosted", "Controllers/Dispatch", "Controllers.Dispatch", true, true)]
    [DataInlineUnit("Hosted", "Controllers/Shipments/Dispatch", "Controllers.Shipments.Dispatch", false, false)]
    [DataInlineUnit("Hosted", "Pages/Dispatch", "Pages.Dispatch", false, false)]
    [DataInlineUnit("Hosted", "Areas/Dispatch/Pages", "Areas.Dispatch.Pages", false, false)]
    [DataInlineUnit("Application", "ServicesV2/Dispatch", "ServicesV2.Dispatch", false, false)]
    [DataInlineUnit("Infra", "Adapters/Dispatch", "Adapters.Dispatch", false, false)]
    [DataInlineUnit("Hosted", "ControllersV2/Dispatch", "ControllersV2.Dispatch", false, false)]
    [DataInlineUnit("Utils", "Dispatch", "Dispatch", false, false)]
    [DataInlineUnit("SharedKernel", "Dispatch", "Dispatch", false, false)]
    public Task Shared_Alias_Only_Applies_At_The_Layer_Owner(string layer, string folder, string ns, bool folderIssue, bool namespaceIssue) =>
        AssertLayerPlacement(layer, folder, ns, "Project", folderIssue, namespaceIssue);

    [Theory]
    [DataInlineUnit("Domain", "Dispatch/Shipments/Dispatch", "Dispatch.Shipments.Dispatch", false, false)]
    [DataInlineUnit("Domain", "Sales/Dispatch/Parcel", "Sales.Dispatch.Parcel", true, true)]
    [DataInlineUnit("Application", "Services/Sales/Dispatch", "Services.Dispatch.Shipments", true, false)]
    [DataInlineUnit("Infra", "Databases/Dispatch/Shipments", "Databases.Sales.Dispatch", false, true)]
    [DataInlineUnit("Hosted", "Controllers/Sales/Dispatch", "Controllers.Sales.Dispatch", true, true)]
    [DataInlineUnit("Hosted", "Pages/Sales/Dispatch", "Pages.Sales.Dispatch", false, false)]
    public Task Folders_Layout_Reserves_The_Domain_Segment(string layer, string folder, string ns, bool folderIssue, bool namespaceIssue) =>
        AssertLayerPlacement(layer, folder, ns, "Folders", folderIssue, namespaceIssue);

    [Theory]
    [DataInlineUnit("Domain", "Shipments/Dispatch", "Shipments.Dispatch",
        "public class DispatchEntity : DRN.Framework.SharedKernel.Domain.SourceKnownEntity { public override DRN.Framework.SharedKernel.Domain.Dto ToDto() => new(this); }")]
    [DataInlineUnit("Hosted", "Pages/Dispatch", "Pages.Dispatch",
        "public class TrackingPage : Microsoft.AspNetCore.Mvc.RazorPages.PageModel;")]
    [DataInlineUnit("Hosted", "Controllers/Shipments", "Controllers.Shipments",
        "[Microsoft.AspNetCore.Mvc.Route(\"Dispatch/{id}\")] public class TrackingController : Microsoft.AspNetCore.Mvc.ControllerBase;")]
    public Task Entity_And_Route_Names_Can_Use_An_Alias(string layer, string folder, string ns, string declaration) =>
        AssertLayerPlacement(layer, folder, ns, "Project", folderIssue: false, namespaceIssue: false, declaration: declaration);

    [Fact]
    public Task Split_Roles_Resolve_The_Logical_Folder_Independently_Of_The_Namespace()
    {
        const string mapping = """
            [assembly: DRN.Conventions.Role("Infra", NamespacePrefix = "Sample.Hosted.Storage", LogicalPathPrefix = "Persistence", Reason = "Embedded storage layer")]
            """;
        return AssertLayerPlacement("Hosted", "Persistence/Databases/Dispatch", "Controllers.Dispatch",
            "Project", folderIssue: true, namespaceIssue: true, extraInput: mapping);
    }

    private static async Task AssertLayerPlacement(string layer, string folder, string ns, string layout, bool folderIssue,
        bool namespaceIssue, string extraInput = "", string declaration = "internal class Parcel;")
    {
        var project = "Sample." + layer;
        var compilation = Compilation($"namespace {project}.{ns}; {declaration}").WithAssemblyName(project);
        var file = Inputs(Alias + "\n" + extraInput, [("Models.cs", folder + "/Models.cs")]);
        var options = new AnalyzerOptions([file], AnalyzerTestCompilation.ConventionOptionsWithProperties(project, ("DrnDomainLayout", layout)));
        var diagnostics = await AnalyzerTestCompilation.Analyze(compilation, new SourceKnownConventionAnalyzer(), options);
        diagnostics.Should().NotContain(d => d.Id == "AD0001" || d.Id == "DRNCONVENTIONINPUT001");
        var warnings = diagnostics.Where(d => d.Id == "DRNSTRUCTURE009").ToArray();
        if (!folderIssue && !namespaceIssue)
        {
            warnings.Should().BeEmpty();
            return;
        }

        var diagnostic = warnings.Should().ContainSingle().Which;
        AnalyzerTestCompilation.LocationText(diagnostic).Should().Be("Parcel");
        var message = diagnostic.GetMessage();
        message.Contains("folder 'Dispatch' should be 'Shipments'", StringComparison.Ordinal).Should().Be(folderIssue);
        message.Contains("namespace 'Dispatch' should be 'Shipments'", StringComparison.Ordinal).Should().Be(namespaceIssue);
    }

    private static Task<ImmutableArray<Diagnostic>> AnalyzeContracts(CSharpCompilation compilation, string alias,
        params (string File, string LogicalPath)[] paths) =>
        AnalyzerTestCompilation.Analyze(compilation.WithAssemblyName("Sample.Contract"), new SourceKnownConventionAnalyzer(),
            AnalyzerTestCompilation.ConventionOptions("Sample.Contract", files: Inputs(alias, paths)));

    private static AnalyzerTestCompilation.InMemoryAdditionalText Inputs(string alias, (string File, string LogicalPath)[] paths)
    {
        var records = paths.Select(path => $"[assembly: DRN.Conventions.Path({SymbolDisplay.FormatLiteral(path.File, true)}, LogicalPath = {SymbolDisplay.FormatLiteral(path.LogicalPath, true)})]");
        return new AnalyzerTestCompilation.InMemoryAdditionalText(ConventionInputs.FileName, """
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Reference("Inventory", Stage = "Complete")]
            """ + "\n" + alias + "\n" + string.Join("\n", records));
    }
}
