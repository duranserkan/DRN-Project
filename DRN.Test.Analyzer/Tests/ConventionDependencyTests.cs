using System.Xml.Linq;
using DRN.Framework.SharedKernel.Analyzers.Conventions;
using Microsoft.CodeAnalysis.Emit;
using static DRN.Test.Analyzer.Tests.ClassificationTestFixture;

namespace DRN.Test.Analyzer.Tests;

public sealed class ConventionDependencyTests
{
    [Theory]
    [DataInline("Orders.Hosted", "Application,Infra")]
    [DataInline("Storage.Infra", "Domain")]
    [DataInline("Business.Domain", "Contract")]
    [DataInline("Business.Application", "")]
    [DataInline("Public.Contract", "")]
    [DataInline("Common.SharedKernel", "")]
    [DataInline("Technical.Utils", "")]
    public void Required_Layers_Should_Be_Directional_And_Progressive(string project, string missing)
    {
        var fixture = Create(project);
        var diagnostics = Analyze(fixture);
        diagnostics.Select(item => item.GetMessage()).Should().BeEquivalentTo(missing.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(role => $"Project '{project}' requires a direct project reference to its '{role}' layer."));
        if (missing.Length == 0)
        {
            diagnostics.Should().BeEmpty();
            return;
        }
        diagnostics.Should().OnlyContain(item => item.Id == "DRNARCHITECTURE006" && item.Severity == DiagnosticSeverity.Warning &&
            item.Location.Kind == LocationKind.ExternalFile && item.Location.GetLineSpan().Path == ConventionInputs.FileName);
    }

    [Theory]
    [DataInline("Application", "Infra")]
    [DataInline("Infra", "Application")]
    public void Hosted_Should_Report_Only_The_Missing_Required_Role(string present, string missing)
    {
        var diagnostic = Analyze(Create("Presentation.Hosted", dependencies: [new("Other." + present)]))
            .Should().ContainSingle().Which;
        diagnostic.GetMessage().Should().Be($"Project 'Presentation.Hosted' requires a direct project reference to its '{missing}' layer.");
        diagnostic.Properties["Target"].Should().Be("Presentation.Hosted:" + missing);
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public void Additional_Valid_Edges_And_Their_Order_Should_Not_Hide_A_Forbidden_Edge(bool reverse)
    {
        Dependency[] dependencies = [new("Sales.Domain"), new("Billing.Domain"), new("Public.Contract"), new("Web.Hosted")];
        if (reverse) Array.Reverse(dependencies);
        var fixture = Create("Storage.Infra", dependencies: dependencies);
        var facts = Facts(fixture);
        ConventionBoundaryAnalysis.Analyze(facts);
        var diagnostic = facts.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("DRNARCHITECTURE003");
        diagnostic.Properties["Target"].Should().Be(ProjectPath("Web.Hosted"));
    }

    [Theory]
    [DataInline("Infra", true)]
    [DataInline("Application", true)]
    [DataInline("Hosted", true)]
    [DataInline("Domain", false)]
    public void Matching_Subdomains_Should_Respect_Assembly_Ownership_And_Referenced_Domain_Layers(string role, bool shared)
    {
        var fixture = Create("Consumer." + role, "namespace Consumer." + role + ".QA; public class Consumer;",
            complete: false, dependencies: [new("Independent.Domain")]);
        var facts = Facts(fixture);
        var consumer = fixture.Compilation.GetTypeByMetadataName("Consumer." + role + ".QA.Consumer")!;
        var dependency = fixture.Compilation.GetTypeByMetadataName("Independent.Domain.QA.DependencyMarker")!;
        facts.Owner(consumer)!.AssemblyName.Should().Be("Consumer." + role);
        facts.Owner(dependency)!.AssemblyName.Should().Be("Independent.Domain");
        facts.UsesOwnSubdomain(consumer, consumer).Should().BeTrue();
        facts.UsesOwnSubdomain(consumer, dependency).Should().Be(shared);
    }

    [Fact]
    public void Module_And_Subdomain_Should_Identify_The_Owner_Among_Sibling_Domain_Projects()
    {
        var fixture = Create("Abc.Application.Orders", "namespace Abc.Application.Orders.QA; public class Consumer;",
            dependencies: [new("Abc.Domain.Orders"), new("Abc.Domain.Campaign")]);
        var facts = Facts(fixture);
        var consumer = fixture.Compilation.GetTypeByMetadataName("Abc.Application.Orders.QA.Consumer")!;
        var orders = fixture.Compilation.GetTypeByMetadataName("Abc.Domain.Orders.QA.DependencyMarker")!;
        var campaign = fixture.Compilation.GetTypeByMetadataName("Abc.Domain.Campaign.QA.DependencyMarker")!;
        facts.Owner(orders)!.Domain.Should().Be("Orders");
        facts.Owner(campaign)!.Domain.Should().Be("Campaign");
        facts.UsesOwnSubdomain(consumer, orders).Should().BeTrue();
        facts.UsesOwnSubdomain(consumer, campaign).Should().BeFalse();
    }

    [Theory]
    [DataInline(0, 2)]
    [DataInline(1, 0)]
    [DataInline(2, 0)]
    public void Hosted_Should_Accept_One_Or_Many_Direct_Application_And_Infra_Projects(int count, int expected)
    {
        var dependencies = Enumerable.Range(1, count).SelectMany(index => new[]
        {
            new Dependency("Business.Application.Service" + index),
            new Dependency("Storage.Databases.Infra.Provider" + index)
        }).ToArray();
        Analyze(Create("Presentation.Hosted", dependencies: dependencies)).Should().HaveCount(expected);
    }

    [Theory]
    [DataInline("Storage.Infra", "Business.Domain", 0, 1)]
    [DataInline("Storage.Infra", "Business.Domain", 1, 0)]
    [DataInline("Storage.Infra", "Business.Domain", 2, 0)]
    [DataInline("Business.Domain", "Public.Contract", 0, 1)]
    [DataInline("Business.Domain", "Public.Contract", 1, 0)]
    [DataInline("Business.Domain", "Public.Contract", 2, 0)]
    public void Infra_And_Domain_Should_Accept_One_Or_Many_Direct_Layers_Across_Name_Prefixes(
        string project, string dependency, int count, int expected)
    {
        var dependencies = Enumerable.Range(1, count).Select(index => new Dependency(dependency + ".Partition" + index)).ToArray();
        Analyze(Create(project, dependencies: dependencies)).Should().HaveCount(expected);
    }

    [Fact]
    public void Two_Hosts_Can_Use_The_Same_Infra_Without_Requiring_A_Reverse_Reference()
    {
        var dependencies = new[] { new Dependency("Business.Application"), new Dependency("Shared.Infra") };
        var web = Create("Web.Hosted", dependencies: dependencies);
        var worker = web with { Name = "Worker.Hosted", Compilation = web.Compilation.WithAssemblyName("Worker.Hosted") };
        Analyze(web).Should().BeEmpty();
        Analyze(worker).Should().BeEmpty();
        Analyze(Create("Shared.Infra", dependencies: [new("Business.Domain")])).Should().BeEmpty();
    }

    [Theory]
    [DataInline("Package")]
    [DataInline("Transitive")]
    public void Domain_Should_Require_A_Direct_Contract_Alongside_Additional_Contracts(string kind)
    {
        var additional = new Dependency("Public.Contract", Kind: kind, PackageId: "External.Models");
        Analyze(Create("Business.Domain", dependencies: [additional]))
            .Should().ContainSingle().Which.Id.Should().Be("DRNARCHITECTURE006");
        var facts = Facts(Create("Business.Domain", dependencies: [new("Business.Contract"), additional]));
        ConventionBoundaryAnalysis.Analyze(facts);
        facts.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInline("Package")]
    [DataInline("Transitive")]
    public void Unmapped_Indirect_Contracts_Should_Not_Defer_The_Missing_Direct_Reference(string kind)
    {
        var fixture = Create("Business.Domain", dependencies: [new("Public.Contract", Kind: kind)]);
        var resolved = fixture.Records.Single(record => record.Get("Stage") == "Resolved");
        var stale = resolved with { Identity = "/old-build/Public.Contract.dll" };
        Analyze(fixture with { Records = fixture.Records.Replace(resolved, stale) })
            .Should().ContainSingle().Which.Id.Should().Be("DRNARCHITECTURE006");
    }

    [Theory]
    [DataInline("Public.Contract", null, null)]
    [DataInline("External.Models", "Public.Contract", null)]
    [DataInline("Public.Contract", "Other.Domain", "DRNARCHITECTURE006")]
    [DataInline("Public.Contract", "", "DRNCONVENTIONINPUT001")]
    public void Direct_Contract_Should_Use_Exported_Identity_Or_Fall_Back_To_Assembly_Name(
        string assemblyName, string? exportedName, string? expectedDiagnostic)
    {
        var metadata = exportedName is null ? "" :
            $"[assembly: System.Reflection.AssemblyMetadata(\"DRN.Conventions.ProjectName\", \"{exportedName}\")]";
        var producer = Compilation(metadata + "\npublic class PackageMarker;").WithAssemblyName(assemblyName);
        var path = "/dependency-tests/" + assemblyName + ".dll";
        var reference = AnalyzerTestCompilation.EmitReference(producer, filePath: path);
        var fixture = Create("Business.Domain");
        var projectPath = ProjectPath(assemblyName);
        var declared = new ConventionInput("Reference", projectPath,
            ImmutableDictionary<string, string>.Empty.Add("Stage", "Project"), fixture.Records.Single().Location);
        var resolved = new ConventionInput("Reference", path,
            ImmutableDictionary<string, string>.Empty.Add("Stage", "Resolved").Add("Project", projectPath),
            fixture.Records.Single().Location);
        var diagnostics = Analyze(fixture with
        {
            Compilation = fixture.Compilation.AddReferences(reference),
            Records = fixture.Records.Add(declared).Add(resolved)
        });
        if (expectedDiagnostic is null) diagnostics.Should().BeEmpty();
        else diagnostics.Should().ContainSingle().Which.Id.Should().Be(expectedDiagnostic);
    }

    [Theory]
    [DataInline(true)]
    [DataInline(false)]
    public void Invalid_Direct_Project_Metadata_Should_Be_Reported_In_Either_Reference_Order(bool contractFirst)
    {
        var fixture = Create("Business.Domain", dependencies: [new("Public.Contract")]);
        const string path = "/dependency-tests/External.Models.dll";
        var projectPath = ProjectPath("External.Models");
        var producer = Compilation("""
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.ProjectName", "")]
            public class Marker;
            """).WithAssemblyName("External.Models");
        var declaredContract = fixture.Records.Single(record => record.Get("Stage") == "Project");
        var resolvedContract = fixture.Records.Single(record => record.Get("Stage") == "Resolved");
        var declaredInvalid = declaredContract with
        {
            Identity = projectPath,
            Fields = declaredContract.Fields.SetItem("Source", projectPath)
        };
        var resolvedInvalid = resolvedContract with
        {
            Identity = path,
            Fields = resolvedContract.Fields.SetItem("Project", projectPath)
        };
        var declaredIndex = fixture.Records.IndexOf(declaredContract);
        var records = fixture.Records
            .Insert(contractFirst ? declaredIndex + 1 : declaredIndex, declaredInvalid)
            .Add(resolvedInvalid);
        var diagnostics = Analyze(fixture with
        {
            Compilation = fixture.Compilation.AddReferences(AnalyzerTestCompilation.EmitReference(producer, filePath: path)),
            Records = records
        });
        diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNCONVENTIONINPUT001");
    }

    [Fact]
    public void Invalid_Transitive_Metadata_Should_Not_Suppress_Missing_Direct_Contract()
    {
        var fixture = Create("Business.Domain", dependencies: [new("Public.Contract", Kind: "Transitive")]);
        const string path = "/dependency-tests/External.Models.dll";
        var producer = Compilation("""
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.ProjectName", "")]
            public class Marker;
            """).WithAssemblyName("External.Models");
        var contract = fixture.Records.Single(record => record.Get("Stage") == "Resolved");
        var invalid = contract with { Identity = path, Fields = contract.Fields.SetItem("Project", ProjectPath("External.Models")) };
        var diagnostics = Analyze(fixture with
        {
            Compilation = fixture.Compilation.AddReferences(AnalyzerTestCompilation.EmitReference(producer, filePath: path)),
            Records = fixture.Records.Add(invalid)
        });
        diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNARCHITECTURE006");
    }

    [Theory]
    [DataInline(true)]
    [DataInline(false)]
    public void Resolved_Project_Metadata_Alone_Should_Not_Establish_A_Direct_Reference(bool hasOriginalProject)
    {
        var fixture = Create("Business.Domain", dependencies: [new("Public.Contract", Kind: "Transitive")]);
        var resolved = fixture.Records.Single(record => record.Get("Stage") == "Resolved");
        var fields = resolved.Fields.Remove("Project");
        if (hasOriginalProject) fields = fields.Add("OriginalProject", ProjectPath("Public.Contract"));
        var diagnostics = Analyze(fixture with { Records = fixture.Records.Replace(resolved, resolved with { Fields = fields }) });
        diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNARCHITECTURE006");
    }

    [Theory]
    [DataInline("External.Models", true)]
    [DataInline("Public.Contract", false)]
    public void Contract_Package_Id_Alone_Should_Not_Satisfy_Domain(string assemblyName, bool resolved)
    {
        Analyze(Create("Business.Domain", dependencies: [new(assemblyName, Kind: "Package", Resolved: resolved, PackageId: "Public.Contract")]))
            .Should().ContainSingle().Which.Id.Should().Be("DRNARCHITECTURE006");
    }

    [Theory]
    [DataInline("Package")]
    [DataInline("Transitive")]
    public void Hosted_And_Infra_Should_Still_Require_Direct_Projects(string kind)
    {
        var hosted = Analyze(Create("Business.Hosted", dependencies: [new("Public.Application", Kind: kind), new("Public.Infra", Kind: kind)]));
        hosted.Should().OnlyContain(item => item.Id == "DRNARCHITECTURE006");
        hosted.Select(item => item.Properties["Target"]).Should().BeEquivalentTo("Business.Hosted:Application", "Business.Hosted:Infra");
        var infra = Analyze(Create("Business.Infra", dependencies: [new("Public.Domain", Kind: kind)]))
            .Should().ContainSingle().Which;
        infra.Id.Should().Be("DRNARCHITECTURE006");
        infra.Properties["Target"].Should().Be("Business.Infra:Domain");
    }

    [Fact]
    public void Transitive_Contract_Should_Not_Excuse_A_Forbidden_Direct_Project()
    {
        var facts = Facts(Create("Business.Domain", dependencies: [new("Public.Infra"), new("Public.Contract", Kind: "Transitive")]));
        ConventionBoundaryAnalysis.Analyze(facts);
        facts.Diagnostics.Select(item => item.Id).Should().BeEquivalentTo("DRNARCHITECTURE003", "DRNARCHITECTURE006");
    }

    [Theory]
    [DataInline(false, true)]
    [DataInline(true, false)]
    public void Missing_Inventory_Or_Unresolved_Project_Edges_Should_Defer_Absence_Claims(bool complete, bool resolved)
    {
        Analyze(Create("Presentation.Hosted", complete: complete,
            dependencies: [new("Business.Application", Resolved: resolved)])).Should().BeEmpty();
    }

    [Fact]
    public void Invalid_Reference_Inventory_Should_Defer_Absence_Claims()
    {
        var fixture = Create("Presentation.Hosted");
        var facts = Facts(fixture);
        facts.Diagnostics.Add(ConventionProject.InputIssue("references", "incomplete", "valid inventory"));
        ConventionDependencyAnalysis.Analyze(facts);
        facts.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNCONVENTIONINPUT001");
    }

    [Fact]
    public void Domain_Without_Populated_Subdomains_Should_Report_The_Project_Requirement()
    {
        var diagnostic = Analyze(Create("Storage.Infra", dependencies: [new("Business.Domain", Subdomain: "")]))
            .Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("DRNOWNERSHIP003");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Warning);
        diagnostic.GetMessage().Should().Be("Infrastructure 'Storage.Infra' requires populated Domain subdomain '<any>'.");
        diagnostic.Location.Kind.Should().Be(LocationKind.ExternalFile);
        diagnostic.Location.GetLineSpan().Path.Should().Be(ConventionInputs.FileName);
    }

    [Fact]
    public void Multiple_Domain_Projects_Should_Contribute_A_Union_Of_Subdomains()
    {
        const string source = """
            namespace Storage.Infra.Sales { public class SalesContext : Microsoft.EntityFrameworkCore.DbContext; }
            namespace Storage.Infra.Billing { public class BillingContext : Microsoft.EntityFrameworkCore.DbContext; }
            """;
        Analyze(Create("Storage.Infra", source, dependencies:
            [new("Commerce.Domain", Subdomain: "Sales"), new("Finance.Domain", Subdomain: "Billing")])).Should().BeEmpty();
        var missing = Analyze(Create("Storage.Infra", source, dependencies: [new("Commerce.Domain", Subdomain: "Sales")]))
            .Should().ContainSingle().Which;
        missing.Id.Should().Be("DRNOWNERSHIP003");
        missing.GetMessage().Should().Be("Infrastructure 'BillingContext' requires populated Domain subdomain 'Billing'.");
        missing.Severity.Should().Be(DiagnosticSeverity.Warning);
        missing.Location.Kind.Should().Be(LocationKind.SourceFile);
        missing.Location.SourceTree!.GetText().ToString(missing.Location.SourceSpan).Should().Be("BillingContext");
        missing.Properties["Target"].Should().Be("T:Storage.Infra.Billing.BillingContext");
    }

    [Theory]
    [DataInline("Domain", "Contract,Utils,SharedKernel")]
    [DataInline("Contract", "SharedKernel")]
    [DataInline("Infra", "Domain,Contract,Utils,SharedKernel")]
    [DataInline("Application", "Domain,Contract,Infra,Utils,SharedKernel")]
    [DataInline("Hosted", "Domain,Contract,Infra,Application,Utils,SharedKernel")]
    [DataInline("Utils", "SharedKernel")]
    [DataInline("SharedKernel", "")]
    public void Every_Direct_Edge_Should_Respect_The_Directional_Role_Matrix(string from, string allowed)
    {
        string[] roles = ["Domain", "Contract", "Infra", "Application", "Hosted", "Utils", "SharedKernel"];
        var fixture = Create("Consumer." + from, complete: false,
            dependencies: roles.Select(role => new Dependency("Different." + role)).ToArray());
        var facts = Facts(fixture);
        ConventionBoundaryAnalysis.Analyze(facts);
        var permitted = allowed.Split(',', StringSplitOptions.RemoveEmptyEntries);
        facts.Diagnostics.Where(item => item.Id == "DRNARCHITECTURE003").Select(item => item.Properties["Target"])
            .Should().BeEquivalentTo(roles.Except(permitted).Select(role => ProjectPath("Different." + role)));
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Production_Analyzer_Should_Expose_Required_Edges_And_Respect_Standard_Severity(bool suppressed)
    {
        var fixture = Create("Public.Hosted");
        fixture = fixture with
        {
            Compilation = fixture.Compilation
                .AddReferences(AnalyzerTestCompilation.UtilsReference)
                .AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
                    using Microsoft.Extensions.DependencyInjection;
                    using DRN.Framework.Utils.DependencyInjection;
                    namespace Public.Hosted;
                    public static class HostedModule
                    {
                        public static IServiceCollection AddHostedServices(this IServiceCollection services)
                        {
                            services.AddServicesWithAttributes();
                            return services;
                        }
                    }
                    """, path: "HostedModule.cs"))
        };
        var compilation = suppressed ? ConventionTestDependencies.SuppressConventions(fixture.Compilation) : fixture.Compilation;
        var input = new ProjectDiagnosticRulesTests.RuleFile(ConventionInputs.FileName,
            "[assembly: DRN.Conventions.Version(\"1\")]\n" + ConventionTestDependencies.Serialize(fixture.Records));
        var diagnostics = await AnalyzerTestCompilation.Analyze(compilation, new SourceKnownConventionAnalyzer(),
            AnalyzerTestCompilation.ConventionOptions(fixture.Name, files: input));
        diagnostics.Should().NotContain(item => item.Id == "AD0001");
        if (suppressed)
        {
            diagnostics.Should().BeEmpty();
            return;
        }
        diagnostics.Should().HaveCount(2);
        diagnostics.Should().OnlyContain(item => item.Id == "DRNARCHITECTURE006");
        if (!suppressed)
            diagnostics.Select(item => item.GetMessage()).Should().BeEquivalentTo(
                "Project 'Public.Hosted' requires a direct project reference to its 'Application' layer.",
                "Project 'Public.Hosted' requires a direct project reference to its 'Infra' layer.");
    }

    private static List<Diagnostic> Analyze(Fixture fixture)
    {
        var facts = Facts(fixture);
        ConventionDependencyAnalysis.Analyze(facts);
        return facts.Diagnostics;
    }

    [Fact]
    public void ReadDirectProjects_Should_Preserve_Order_And_Deduplicate_Dual_Key_Matches()
    {
        var location = Location.Create(ConventionInputs.FileName, new(0, 1), new(new(0, 0), new(0, 1)));
        var commerce = Compilation("""
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.ProjectName", "Commerce.Domain")]
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.RootNamespace", "Commerce.Domain")]
            namespace Commerce.Domain.Sales;
            public class Sale;
            """).WithAssemblyName("Commerce.Domain");
        var finance = Compilation("""
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.ProjectName", "Finance.Domain")]
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.RootNamespace", "Finance.Domain")]
            namespace Finance.Domain.Billing;
            public class Invoice;
            """).WithAssemblyName("Finance.Domain");
        var commercePath = "/dependency-tests/Commerce.Domain.dll";
        var financePath = "/dependency-tests/Finance.Domain.dll";
        var compilation = Compilation("public class Consumer;", "Consumer.cs").WithAssemblyName("Storage.Infra")
            .AddReferences(
                AnalyzerTestCompilation.EmitReference(commerce, commercePath),
                AnalyzerTestCompilation.EmitReference(finance, financePath));
        ConventionInput[] references =
        [
            new("Reference", ProjectPath("Commerce.Domain"), ImmutableDictionary<string, string>.Empty
                .Add("Stage", "Project").Add("Source", ProjectPath("Commerce.Domain")), location),
            new("Reference", ProjectPath("Finance.Domain"), ImmutableDictionary<string, string>.Empty
                .Add("Stage", "Project").Add("Source", ProjectPath("Finance.Domain")), location),
            new("Reference", commercePath, ImmutableDictionary<string, string>.Empty
                .Add("Stage", "Resolved")
                .Add("Project", ProjectPath("Commerce.Domain"))
                .Add("OriginalProject", ProjectPath("Commerce.Domain")), location),
            new("Reference", financePath, ImmutableDictionary<string, string>.Empty
                .Add("Stage", "Resolved")
                .Add("OriginalProject", ProjectPath("Finance.Domain")), location)
        ];
        var facts = Facts(new Fixture("Storage.Infra", compilation, [.. references]));
        var resolved = ConventionDependencyAnalysis.ReadDirectProjects(facts, references);
        resolved.Should().NotBeNull();
        resolved.Select(item => item.Project.AssemblyName).Should().Equal("Commerce.Domain", "Finance.Domain");
    }

    [Fact]
    public void Reference_Assembly_Paths_Should_Satisfy_ReadDirectProjects_Dependency_And_Boundary_Checks()
    {
        var location = Location.Create(ConventionInputs.FileName, new(0, 1), new(new(0, 0), new(0, 1)));
        var domain = Compilation("""
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.ProjectName", "Commerce.Domain")]
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.RootNamespace", "Commerce.Domain")]
            namespace Commerce.Domain.Sales;
            public class SaleEntity;
            """).WithAssemblyName("Commerce.Domain");
        var hosted = Compilation("""
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.ProjectName", "Web.Hosted")]
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.RootNamespace", "Web.Hosted")]
            namespace Web.Hosted;
            public class HomeMarker;
            """).WithAssemblyName("Web.Hosted");
        var emitOptions = new EmitOptions(metadataOnly: true);
        var domainRefPath = "/dependency-tests/Commerce.Domain/obj/Debug/net11.0/ref/Commerce.Domain.dll";
        var hostedRefPath = "/dependency-tests/Web.Hosted/obj/Debug/net11.0/ref/Web.Hosted.dll";
        var compilation = Compilation("""
            namespace Storage.Infra.Sales;
            public class SalesContext : Microsoft.EntityFrameworkCore.DbContext;
            """, "Sales/SalesContext.cs").WithAssemblyName("Storage.Infra")
            .AddReferences(AnalyzerTestCompilation.EntityFrameworkReference)
            .AddReferences(
                AnalyzerTestCompilation.EmitReference(domain, domainRefPath, emitOptions),
                AnalyzerTestCompilation.EmitReference(hosted, hostedRefPath, emitOptions));
        ConventionInput[] records =
        [
            new("Reference", "Inventory", ImmutableDictionary<string, string>.Empty.Add("Stage", "Complete"), location),
            new("Reference", ProjectPath("Commerce.Domain"), ImmutableDictionary<string, string>.Empty
                .Add("Stage", "Project").Add("Source", ProjectPath("Commerce.Domain")), location),
            new("Reference", ProjectPath("Web.Hosted"), ImmutableDictionary<string, string>.Empty
                .Add("Stage", "Project").Add("Source", ProjectPath("Web.Hosted")), location),
            new("Reference", domainRefPath, ImmutableDictionary<string, string>.Empty
                .Add("Stage", "Resolved").Add("Project", ProjectPath("Commerce.Domain")), location),
            new("Reference", hostedRefPath, ImmutableDictionary<string, string>.Empty
                .Add("Stage", "Resolved").Add("Project", ProjectPath("Web.Hosted")), location)
        ];

        var facts = Facts(new Fixture("Storage.Infra", compilation, [.. records]));
        ConventionDependencyAnalysis.Analyze(facts);
        ConventionBoundaryAnalysis.Analyze(facts);
        facts.Diagnostics.Should().NotContain(item => item.Id == "DRNARCHITECTURE006" || item.Id == "DRNOWNERSHIP003");
        var edge = facts.Diagnostics.Where(item => item.Id == "DRNARCHITECTURE003").Should().ContainSingle().Which;
        edge.Properties["Target"].Should().Be(ProjectPath("Web.Hosted"));
    }

    [Fact]
    public void SharedKernel_Conventions_Targets_And_Props_Should_Capture_Direct_Projects_RefAssemblies_And_Deduplicate_Analyzers()
    {
        var conventionsTargets = XDocument.Load(FindSharedKernelFile("buildTransitive", "Conventions", "DRN.Framework.SharedKernel.Conventions.targets"));
        var captureTarget = conventionsTargets.Descendants("Target")
            .Single(target => target.Attribute("Name")?.Value == "_CaptureDrnDirectProjectReferences");
        var beforeTargets = captureTarget.Attribute("BeforeTargets");
        beforeTargets.Should().NotBeNull();
        beforeTargets.Value.Split(';').Should().Contain("IncludeTransitiveProjectReferences");
        var condition = captureTarget.Descendants("_DrnDirectProjectReference").Should().ContainSingle()
            .Which.Attribute("Condition");
        condition.Should().NotBeNull();
        condition.Value.Should().Contain("ReferenceOutputAssembly");

        var prepareTarget = conventionsTargets.Descendants("Target")
            .Single(target => target.Attribute("Name")?.Value == "_PrepareDrnConventionInputs");
        var dependsOnTargets = prepareTarget.Attribute("DependsOnTargets");
        dependsOnTargets.Should().NotBeNull();
        dependsOnTargets.Value.Split(';')
            .Should().Contain(["_CaptureDrnDirectProjectReferences", "ResolveReferences", "FindReferenceAssembliesForReferences"]);
        prepareTarget.Descendants("_DrnConventionInput")
            .Single(item => item.Elements("Stage").Any(stage => stage.Value == "Project"))
            .Element("_Parameter1")!.Value.Should().Contain("_DrnDirectProjectReference");
        prepareTarget.Descendants("_DrnResolvedReference")
            .Select(item => item.Attribute("Include")?.Value)
            .Should().Equal("@(ReferencePathWithRefAssemblies)", "@(ReferencePath)");

        var props = XDocument.Load(FindSharedKernelFile("buildTransitive", "DRN.Framework.SharedKernel.props"));
        props.Descendants("Analyzer").Select(item => item.Attribute("Remove")?.Value)
            .Where(value => value is not null).Should().HaveCount(2);

        var targets = XDocument.Load(FindSharedKernelFile("buildTransitive", "DRN.Framework.SharedKernel.targets"));
        targets.Descendants("InterceptorsNamespaces").Single().Value.Split(';')
            .Should().Contain(["$(InterceptorsNamespaces)", "DRN.Framework.Utils.DependencyInjection.Generated"]);
        var addAnalyzersTarget = targets.Descendants("Target")
            .Single(target => target.Attribute("Name")?.Value == "DrnSharedKernelAddPackagedAnalyzers");
        addAnalyzersTarget.Descendants("Analyzer").Select(item => item.Attribute("Remove")?.Value)
            .Where(value => value is not null).Should().HaveCount(2);
    }

    private static string FindSharedKernelFile(params string[] pathSegments)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var path = Path.Combine([directory.FullName, "DRN.Framework.SharedKernel", .. pathSegments]);
            if (File.Exists(path)) return path;
            directory = directory.Parent;
        }
        throw new FileNotFoundException($"Could not find {Path.Combine(pathSegments)} from the test output directory.");
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Name, string Subdomain), MetadataReference> DependencyReferences = new();

    private static ConventionFacts Facts(Fixture fixture)
    {
        var options = AnalyzerTestCompilation.ConventionOptionsProvider(fixture.Name);
        return new(fixture.Compilation, ConventionProject.Read(fixture.Compilation, options.GlobalOptions),
            new(fixture.Records, []), options, CancellationToken.None);
    }

    private static Fixture Create(string name, string source = "public class Consumer;", bool complete = true,
        params Dependency[] dependencies)
    {
        var compilation = Compilation(source, "Consumer.cs").WithAssemblyName(name)
            .AddReferences(AnalyzerTestCompilation.EntityFrameworkReference);
        var records = ImmutableArray.CreateBuilder<ConventionInput>();
        var location = Location.Create(ConventionInputs.FileName, new(0, 1), new(new(0, 0), new(0, 1)));
        if (complete) records.Add(new("Reference", "Inventory", ImmutableDictionary<string, string>.Empty.Add("Stage", "Complete"), location));
        foreach (var dependency in dependencies)
        {
            var assemblyPath = "/dependency-tests/" + dependency.Name + ".dll";
            var dependencyReference = DependencyReferences.GetOrAdd((dependency.Name, dependency.Subdomain), static key =>
            {
                var ns = key.Name + (key.Subdomain.Length > 0 ? "." + key.Subdomain : "");
                var producer = Compilation($$"""
                    [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.ProjectName", "{{key.Name}}")]
                    [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.RootNamespace", "{{key.Name}}")]
                    namespace {{ns}};
                    public class DependencyMarker;
                    """).WithAssemblyName(key.Name);
                return AnalyzerTestCompilation.EmitReference(producer, filePath: "/dependency-tests/" + key.Name + ".dll");
            });
            compilation = compilation.AddReferences(dependencyReference);
            if (dependency.Kind == "Project")
                records.Add(new("Reference", ProjectPath(dependency.Name), ImmutableDictionary<string, string>.Empty
                    .Add("Stage", "Project").Add("Source", ProjectPath(dependency.Name)), location));
            else if (dependency.Kind == "Package")
                records.Add(new("Reference", dependency.PackageId ?? dependency.Name, ImmutableDictionary<string, string>.Empty.Add("Stage", "Package"), location));
            if (!dependency.Resolved) continue;
            var fields = ImmutableDictionary<string, string>.Empty.Add("Stage", "Resolved");
            if (dependency.Kind is "Project" or "Transitive") fields = fields.Add("Project", ProjectPath(dependency.Name));
            if (dependency.Kind == "Package") fields = fields.Add("Package", dependency.PackageId ?? dependency.Name);
            records.Add(new("Reference", assemblyPath, fields, location));
        }
        compilation.AssertNoCompilerErrors();
        return new(name, compilation, records.ToImmutable());
    }

    private static string ProjectPath(string name) => "/dependency-tests/" + name + ".csproj";
    private sealed record Dependency(string Name, string Subdomain = "QA", string Kind = "Project", bool Resolved = true, string? PackageId = null);
    private sealed record Fixture(string Name, CSharpCompilation Compilation, ImmutableArray<ConventionInput> Records);
}
