extern alias SharedKernelAnalyzers;
using DRN.Framework.SharedKernel.Analyzers.Conventions;
using ConventionInputLimits = SharedKernelAnalyzers::DRN.Framework.SharedKernel.Analyzers.Conventions.ConventionInputLimits;
using ConventionInputSyntax = SharedKernelAnalyzers::DRN.Framework.SharedKernel.Analyzers.Conventions.ConventionInputSyntax;
using static DRN.Test.Analyzer.Tests.ClassificationTestFixture;
using static DRN.Test.Analyzer.Tests.ProjectDiagnosticRulesTests;

namespace DRN.Test.Analyzer.Tests;

public sealed class ConventionInputTests
{
    [Theory]
    [DataInline("Sample.Domain", "Domain")]
    [DataInline("DRN.Nexus.Infra", "Infra")]
    [DataInline("Sample.Contract", "Contract")]
    [DataInline("Sample.Application", "Application")]
    [DataInline("Sample.Hosted", "Hosted")]
    [DataInline("Sample.Utils", "Utils")]
    [DataInline("Sample.SharedKernel", "SharedKernel")]
    [DataInline("Company.Shop.Infra.Postgres", "Infra")]
    [DataInline("abc.infra.orders", "Infra")]
    [DataInline("DRN.Nexus.Application.Orders", "Application")]
    public void Project_Identity_Should_Use_The_Declared_Name_Independent_Of_Assembly_Name(string name, string role)
    {
        var project = ConventionProject.Read(Compilation("public class Marker;").WithAssemblyName("Published.Library"),
            new AnalyzerTestCompilation.ConfigOptions(new Dictionary<string, string>
            {
                ["build_property.MSBuildProjectName"] = name,
                ["build_property.RootNamespace"] = name
            }));

        project.Enabled.Should().BeTrue();
        project.Name.Should().Be(name);
        project.Role.Should().Be(role);
        project.RootNamespace.Should().Be(name);
        project.AssemblyName.Should().Be("Published.Library");
        project.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void Different_RootNamespace_Should_Report_The_Canonical_Spelling()
    {
        var options = new Dictionary<string, string>
        {
            ["build_property.MSBuildProjectName"] = "Abc.Application.Orders",
            ["build_property.RootNamespace"] = "abc.Application.Orders"
        };
        var project = ConventionProject.Read(Compilation("public class Marker;"), new AnalyzerTestCompilation.ConfigOptions(options));
        project.Enabled.Should().BeTrue();
        project.Role.Should().Be("Application");
        project.Diagnostics.Should().ContainSingle().Which.GetMessage().Should().Contain("RootNamespace").And.Contain("Abc.Application.Orders");
    }

    [Theory]
    [DataInline("Library", false, 0)]
    [DataInline("Sample.domain", true, 0)]
    [DataInline("Sample.Domain.Tests", false, 0)]
    [DataInline("Sample.Test.Infra", false, 0)]
    [DataInline("Sample.Testing.Domain", false, 0)]
    [DataInline("DRN.Framework.Utils", false, 0)]
    [DataInline("DRN.Framework.SharedKernel", false, 0)]
    [DataInline("Sample.Domain.Analyzers", false, 0)]
    [DataInline("Sample.Domain.Analyzer", false, 0)]
    [DataInline("Sample.Domain.CodeFixes", false, 0)]
    [DataInline("Sample.Hosting.Generators", false, 0)]
    [DataInline("Sample.Hosting.Generator", false, 0)]
    [DataInline("Sample.Domain.Infra", false, 1)]
    [DataInline("Sample.Infra.Infrastructure", true, 0)]
    [DataInline("Infra", false, 1)]
    [DataInline("Sample.DomainHelpers", false, 0)]
    [DataInline("Sample.InfrastructureHelpers", false, 0)]
    [DataInline("Sample..Domain", false, 1)]
    [DataInline("drn.abc.application", true, 0)]
    [DataInline("drn.application.orders.campaign", false, 1)]
    [DataInline("abc.application.", false, 1)]
    [DataInline("1abc.Application", false, 1)]
    [DataInline("Abc.Application.order-items", false, 1)]
    public void Activation_Should_Use_Unambiguous_Role_Tokens_And_Exclude_Support_Projects(string name,
        bool expected, int errors)
    {
        var project = ConventionProject.Read(Compilation("public class Marker;"), new AnalyzerTestCompilation.ConfigOptions(new Dictionary<string, string>
        {
            ["build_property.MSBuildProjectName"] = name,
            ["build_property.RootNamespace"] = name
        }));
        project.Enabled.Should().Be(expected);
        project.Diagnostics.Should().HaveCount(errors).And.OnlyContain(diagnostic => diagnostic.Id == "DRNCONVENTIONINPUT001");
    }

    [Fact]
    public void Assembly_Name_Should_Supply_Identity_When_The_Standard_Project_Name_Is_Unavailable()
    {
        var project = ConventionProject.Read(Compilation("public class Marker;").WithAssemblyName("Sample.Infra.Postgres"),
            new AnalyzerTestCompilation.ConfigOptions(new Dictionary<string, string> { ["build_property.RootNamespace"] = "Sample.Infra.Postgres" }));
        project.Enabled.Should().BeTrue();
        project.Name.Should().Be("Sample.Infra.Postgres");
        project.Role.Should().Be("Infra");
        project.Module.Should().Be("Postgres");
        project.DefaultDomain.Should().Be("Postgres");
        project.Diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInline("DRN.Nexus.Domain", "Nexus", "")]
    [DataInline("DRN.Nexus.Domain.Orders", "Orders", "Orders")]
    public void Layer_Should_Delimit_Organization_And_Optional_Module(string name, string domain, string module)
    {
        var project = ConventionProject.Read(Compilation("public class Marker;"), AnalyzerTestCompilation.ConventionOptionsProvider(name).GlobalOptions);
        project.Enabled.Should().BeTrue();
        project.Diagnostics.Should().BeEmpty();
        project.DefaultDomain.Should().Be(domain);
        project.Module.Should().Be(module);
    }

    [Theory]
    [DataInline("DRN.Nexus")]
    [DataInline("Sample.Host.Web")]
    [DataInline("Sample.Hosting.Worker")]
    [DataInline("Sample.Contracts.Public")]
    [DataInline("Company.Shop.Infrastructure.Postgres")]
    public void Names_Without_A_Canonical_Layer_Should_Allow_Independent_Root_Namespaces(string name)
    {
        var options = AnalyzerTestCompilation.ConventionOptionsProvider(name, "Independent.Root");
        var project = ConventionProject.Read(Compilation("public class Marker;"), options.GlobalOptions);
        project.Enabled.Should().BeFalse();
        project.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public void Missing_RootNamespace_Should_Not_Be_Replaced_With_Assembly_Identity()
    {
        var project = ConventionProject.Read(Compilation("public class Marker;").WithAssemblyName("Sample.Domain"),
            new AnalyzerTestCompilation.ConfigOptions(new Dictionary<string, string>
            {
                ["build_property.MSBuildProjectName"] = "Sample.Domain"
            }));
        project.Diagnostics.Should().ContainSingle().Which.GetMessage().Should().Contain("RootNamespace");
    }

    [Theory]
    [DataInline("QA\\Read\\Configurations", true)]
    [DataInline("QA/Read/Configurations", true)]
    [DataInline("../Outside", false)]
    [DataInline("QA/../Outside", false)]
    [DataInline("/Outside", false)]
    [DataInline("C:\\Outside", false)]
    [DataInline("QA//Configurations", false)]
    public void Logical_Paths_Should_Normalize_Separators_Without_Allowing_Traversal(string path, bool expected) =>
        ConventionProject.IsLogicalPath(path).Should().Be(expected);

    [Fact]
    public void Msbuild_SymbolTarget_Should_Preserve_The_Exception_Target()
    {
        var input = Read("""
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Exception("DRNOWNERSHIP002", SymbolTarget = "M:Shop.Application.Sales.Reader.Read", Reason = "Reviewed coupling")]
            """);
        input.Diagnostics.Should().BeEmpty();
        input.Records[1].Get("Target").Should().Be("M:Shop.Application.Sales.Reader.Read");
        input.Records[1].Get("Reason").Should().Be("Reviewed coupling");
    }

    [Fact]
    public void Duplicate_Exception_Target_Aliases_Should_Be_Rejected()
    {
        var input = Read("""
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Exception("DRNOWNERSHIP002", SymbolTarget = "T:Shop.Reader", Target = "T:Shop.Other")]
            """);
        input.Diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNCONVENTIONINPUT001");
        input.Records.Should().NotContain(record => record.Kind == "Exception");
    }

    [Fact]
    public void Input_Data_Should_Preserve_Quotes_Separators_And_Reasons_Without_Evaluation()
    {
        const string reason = "Identity alias; preserve \"named\" storage.\nReviewed owner.";
        var input = Read("[assembly: DRN.Conventions.Version(\"1\")]\n" +
                         "[assembly: DRN.Conventions.Context(\"Sample.Infra.Identity.SampleIdentityContext\", " +
                         "Reason = " + SymbolDisplay.FormatLiteral(reason, true) + ", Subdomain = \"Identity\")]");
        input.Diagnostics.Should().BeEmpty();
        input.Records[1].Get("Reason").Should().Be(reason);
        input.Records[1].Get("Subdomain").Should().Be("Identity");
        input.Records[1].Location.Kind.Should().Be(LocationKind.ExternalFile);
        input.Records[1].Location.GetLineSpan().StartLinePosition.Line.Should().Be(1);
    }

    [Theory]
    [DataInline("[assembly: DRN.Conventions.Version(1)]")]
    [DataInline("[assembly: DRN.Conventions.Version(\"2\")]")]
    [DataInline("[assembly: DRN.Conventions.Version(\"1\")][assembly: DRN.Conventions.Version(\"1\")]")]
    [DataInline("[assembly: DRN.Conventions.Context(System.Environment.MachineName)]")]
    [DataInline("[assembly: Other.Context(\"1\")]")]
    [DataInline("class Executable { }")]
    public void Malformed_Or_Nonliteral_Input_Should_Report_Incomplete_Evidence(string source) =>
        Read(source).Diagnostics.Should().NotBeEmpty().And.OnlyContain(diagnostic => diagnostic.Id == "DRNCONVENTIONINPUT001");

    [Fact]
    public void Wrapped_String_Literals_Should_Preserve_Build_Fragment_Data()
    {
        var input = Read("""
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Context("Sample.Infra." + "QA.QAContext", Reason = ("Reviewed " + "mapping"))]
            """);
        input.Diagnostics.Should().BeEmpty();
        input.Records[1].Identity.Should().Be("Sample.Infra.QA.QAContext");
        input.Records[1].Get("Reason").Should().Be("Reviewed mapping");
    }

    [Fact]
    public void Missing_Duplicate_And_Overlarge_Input_Should_Not_Appear_Valid()
    {
        ConventionInputs.Read(new AnalyzerOptions([]), CancellationToken.None).Diagnostics.Should().ContainSingle();
        var file = new RuleFile(ConventionInputs.FileName, "[assembly: DRN.Conventions.Version(\"1\")]");
        ConventionInputs.Read(new AnalyzerOptions([file, file]), CancellationToken.None).Diagnostics.Should().ContainSingle();
        Read(new string(' ', 1_048_577)).Diagnostics.Should().ContainSingle();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var token = cancellation.Token;
        var read = () => ConventionInputs.Read(new AnalyzerOptions([file]), token);
        read.Should().Throw<OperationCanceledException>();
    }

    [Fact]
    public void Ownership_Attribute_Should_Survive_Reference_Assembly_Emission()
    {
        var compilation = Compilation("""
            using DRN.Framework.SharedKernel.Attributes;
            namespace Sample.Domain.Identity;
            [SourceKnownSubdomain("Identity", Reason = "Authentication account ownership")]
            public class Account;
            """);
        compilation.AssertNoCompilerErrors();
        var reference = AnalyzerTestCompilation.EmitReference(compilation, options: AnalyzerTestCompilation.ReferenceAssemblyOptions);
        var consumer = Compilation("public class Consumer;").WithAssemblyName("Consumer").AddReferences(reference);
        var account = consumer.GetTypeByMetadataName("Sample.Domain.Identity.Account")!;
        var attribute = account.GetAttributes().Single(item => item.AttributeClass?.Name == "SourceKnownSubdomainAttribute");
        attribute.ConstructorArguments[0].Value.Should().Be("Identity");
        attribute.NamedArguments.Single().Value.Value.Should().Be("Authentication account ownership");
    }

    [Theory]
    [DataInline("[module: DRN.Conventions.Version(\"1\")]")]
    [DataInline("[assembly: DRN.Conventions.Version(Identity = \"1\")]")]
    [DataInline("[assembly: DRN.Conventions.Version(\"1\", Extra = \"x\")]")]
    [DataInline("extern alias Untrusted; [assembly: DRN.Conventions.Version(\"1\")]")]
    [DataInline("[assembly: DRN.Conventions.Version(\"1\")][assembly: Unknown.Record(\"x\")]")]
    public void Unsupported_Data_Fragment_Should_Fail_Closed(string source)
    {
        var input = Read(source);
        input.Diagnostics.Should().NotBeEmpty();
        input.Records.Should().BeEmpty();
    }

    [Fact]
    public void Identical_Records_Should_Be_Idempotent_And_Contradictory_Targets_Should_Fail_Closed()
    {
        const string source = """
            using System;
            using System.Reflection;
            [assembly: DRN.Conventions.Version(("" + "1"))]
            [assembly: DRN.Conventions.Context("Sample.Context", Subdomain = "QA", Reason = "reviewed")]
            [assembly: DRN.Conventions.Context(("Sample." + "Context"), Reason = "reviewed", Subdomain = "QA")]
            """;
        var same = Read(source);
        same.Diagnostics.Should().BeEmpty();
        same.Records.Should().HaveCount(2);
        var conflict = Read(source + "[assembly: DRN.Conventions.Context(\"Sample.Context\", Subdomain = \"Other\")]");
        conflict.Records.Should().BeEmpty();
        conflict.Diagnostics.Should().ContainSingle().Which.GetMessage().Should().Contain("contradictory");
    }

    [Fact]
    public void Repeated_Subdomain_Aliases_Are_Idempotent_And_Conflicting_Targets_Reject_The_Fragment()
    {
        const string version = """[assembly: DRN.Conventions.Version("1")]""";
        const string alias = """[assembly: DRN.Conventions.SubdomainAlias("Dispatch", Subdomain = "Shipments")]""";
        var repeated = Read(version + alias + alias);
        repeated.Diagnostics.Should().BeEmpty();
        repeated.Records.Should().ContainSingle(record => record.Kind == "SubdomainAlias");

        var conflict = Read(version + alias + """[assembly: DRN.Conventions.SubdomainAlias("Dispatch", Subdomain = "Orders")]""");
        conflict.Records.Should().BeEmpty();
        var diagnostic = conflict.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("DRNCONVENTIONINPUT001");
        diagnostic.GetMessage().Should().Contain("contradictory");
    }

    [Fact]
    public void Equivalent_Shared_Message_Declarations_Preserve_The_Other_Convention_Inputs()
    {
        const string records = """
            [assembly: DRN.Conventions.ContractMessage("Freight.Contract.Shipping.WindowRequest", Shared = "True")]
            [assembly: DRN.Conventions.Path("Window.cs", LogicalPath = "Shipping/Window.cs")]
            [assembly: DRN.Conventions.ContractMessage("Freight.Contract.Shipping.WindowRequest", Shared = "true")]
            """;
        var inputs = Read("""[assembly: DRN.Conventions.Version("1")]""" + "\n" + records);
        inputs.Diagnostics.Should().BeEmpty();
        inputs.Records.Select(input => input.Kind).Should().BeEquivalentTo("Version", "ContractMessage", "Path");
        inputs.Records.Single(input => input.Kind == "ContractMessage").Get("Shared").Should().Be("true");
        SupportsGeneration(records).Should().BeTrue();
    }

    [Fact]
    public void A_Contract_Message_Cannot_Have_Both_Shared_And_Entity_Ownership_Records()
    {
        var inputs = Read("""
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.ContractMessage("Freight.Contract.Shipping.WindowRequest", Shared = "true")]
            [assembly: DRN.Conventions.ContractMessage("Freight.Contract.Shipping.WindowRequest", Dto = "Freight.Contract.Shipping.Parcels.ParcelDto")]
            """);
        inputs.Records.Should().BeEmpty();
        var diagnostic = inputs.Diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("DRNCONVENTIONINPUT001");
        diagnostic.GetMessage().Should().Contain("contradictory");
    }

    [Fact]
    public void Record_Limit_Should_Count_Identical_Records_Before_Deduplication()
    {
        var source = "[assembly: DRN.Conventions.Version(\"1\")]" + string.Concat(Enumerable.Repeat(
            "[assembly: DRN.Conventions.Path(\"x\", LogicalPath = \"x\")]", ConventionInputLimits.MaxRecords));
        var input = Read(source);
        input.Records.Should().BeEmpty();
        input.Diagnostics.Should().ContainSingle().Which.GetMessage().Should().Contain("record limit");
    }

    [Theory]
    [DataInline("[assembly: DRN.Conventions.Path(\"/source/User.cs\", LogicalPath = \"QA/User.cs\")]", true)]
    [DataInline("[assembly: DRN.Conventions.Path(\"/source/User.cs\", LogicalPath = \"QA/../User.cs\")]", false)]
    [DataInline("[assembly: DRN.Conventions.Reference(\"Inventory\", Stage = \"Complete\")]", true)]
    [DataInline("[assembly: DRN.Conventions.Reference(\"Other\", Stage = \"Complete\")]", false)]
    [DataInline("[assembly: DRN.Conventions.Reference(\"Inventory\", Stage = \"Custom\")]", false)]
    [DataInline("[assembly: DRN.Conventions.Ownership(\"Sample.User\", Subdomain = \"QA\", Kind = \"Entity\")]", true)]
    [DataInline("[assembly: DRN.Conventions.Ownership(\"Sample.User\", Subdomain = \"QA\", Kind = \"Helper\")]", false)]
    [DataInline("[assembly: DRN.Conventions.Registration(\"Sample.Service\", Service = \"\")]", false)]
    [DataInline("[assembly: DRN.Conventions.Configuration(\"Sample.Mapping\", Context = \"\")]", false)]
    [DataInline("""[assembly: DRN.Conventions.SubdomainAlias("Dispatch", Subdomain = "Shipments")]""", true)]
    [DataInline("""[assembly: DRN.Conventions.SubdomainAlias("Dispatch")]""", false)]
    [DataInline("""[assembly: DRN.Conventions.SubdomainAlias("Order.Dispatch", Subdomain = "Shipments")]""", false)]
    [DataInline("""[assembly: DRN.Conventions.SubdomainAlias("Dispatch", Subdomain = "Order.Shipments")]""", false)]
    [DataInline("""[assembly: DRN.Conventions.SubdomainAlias("Dispatch", Subdomain = "Dispatch")]""", false)]
    [DataInline("[assembly: DRN.Conventions.ContractMessage(\"Freight.WindowRequest\", Dto = \"Freight.ParcelDto\")]", true)]
    [DataInline("[assembly: DRN.Conventions.ContractMessage(\"Freight.WindowResponse\", Shared = \"true\")]", true)]
    [DataInline("[assembly: DRN.Conventions.ContractMessage(\"Freight.WindowResponse\")]", false)]
    [DataInline("[assembly: DRN.Conventions.ContractMessage(\"Freight.WindowRequest\", Dto = \"Freight.ParcelDto\", Shared = \"true\")]", false)]
    public void Generation_Should_Reject_Invalid_Structural_Field_Values(string record, bool supported)
        => SupportsGeneration(record).Should().Be(supported);

    [Theory]
    [DataInline("Shipments", "Orders", false)]
    [DataInline("Legacy", "Dispatch", false)]
    [DataInline("Shipments", "Dispatch", false)]
    [DataInline("Bookings", "Shipments", true)]
    [DataInline("Dispatch", "Shipments", true)]
    [DataInline("shipments", "Orders", true)]
    public void Generation_Requires_Every_Alias_To_Point_Directly_To_A_Canonical_Subdomain(
        string secondAlias, string secondTarget, bool supported)
    {
        var records = $"""
            [assembly: DRN.Conventions.SubdomainAlias("Dispatch", Subdomain = "Shipments")]
            [assembly: DRN.Conventions.SubdomainAlias("{secondAlias}", Subdomain = "{secondTarget}")]
            """;
        SupportsGeneration(records).Should().Be(supported);
    }

    [Fact]
    public void Exception_Records_Should_Accept_Each_Convention_Prefix_And_Require_Three_Digits()
    {
        static string ExceptionRecord(string rule) => $$"""
            [assembly: DRN.Conventions.Exception("{{rule}}", SymbolTarget = "T:Sample.User",
                Reason = "Reviewed legacy boundary", Owner = "Domain team", Review = "9999-12-31")]
            """;
        foreach (var descriptor in ConventionDiagnosticDescriptors.All)
            SupportsGeneration(ExceptionRecord(descriptor.Id)).Should().BeTrue(descriptor.Id);
        foreach (var invalid in new[] { "DRNENTITY013", "DRNUNKNOWN001", "DRNARCHITECTURE01", "DRNARCHITECTURE0001", "DRNPERSISTENCE00A" })
            SupportsGeneration(ExceptionRecord(invalid)).Should().BeFalse(invalid);
    }

    private static bool SupportsGeneration(string record)
    {
        var text = Microsoft.CodeAnalysis.Text.SourceText.From("[assembly: DRN.Conventions.Version(\"1\")]" + record);
        var root = ConventionInputSyntax.Parse(text, "DrnConventionInputs.g.cs", CancellationToken.None, out _);
        root.Should().NotBeNull();
        return ConventionInputSyntax.SupportsGeneration(root, CancellationToken.None);
    }

    private static ConventionInputs Read(string source) => ConventionInputs.Read(
        new AnalyzerOptions([new RuleFile(ConventionInputs.FileName, source)]), CancellationToken.None);
}
