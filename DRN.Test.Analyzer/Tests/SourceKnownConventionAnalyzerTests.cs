using System.Diagnostics.CodeAnalysis;
using DRN.Framework.SharedKernel.Analyzers.Conventions;
using static DRN.Test.Analyzer.Tests.ClassificationTestFixture;
using static DRN.Test.Analyzer.Tests.ProjectDiagnosticRulesTests;

namespace DRN.Test.Analyzer.Tests;

[SuppressMessage("ReSharper", "AccessToDisposedClosure")]
public sealed class SourceKnownConventionAnalyzerTests
{
    private static readonly string[] MissingInputMessages =
    [
        "Convention input 'DrnConventionInputs.g.cs' is missing. Declare one valid build-generated convention input file.",
        "Convention input 'Sample.Domain.QA.Payload' is missing logical source placement. Declare one valid Compile or Link path."
    ];
    [Fact]
    public async Task Unidentified_Project_Should_Leave_Conventions_Inactive()
    {
        var compilation = Compilation("public class Marker;");
        var diagnostics = await AnalyzerTestCompilation.Analyze(compilation, new SourceKnownConventionAnalyzer(), new AnalyzerOptions([]));
        diagnostics.Should().BeEmpty();
    }

    [Theory]
    [DataInline("Sample.Domain.Tests", "Sample.Domain.Tests", "")]
    [DataInline("Sample.Domain.Tests", "Separate.Root", "RootNamespace")]
    [DataInline("Shop.Framework.Domain.X.Y", "Shop.Framework.Domain.X.Y", "MSBuildProjectName")]
    [DataInline("Shop.Framework.Tools.X.Y", "Separate.Root", "")]
    public async Task Support_Projects_Should_Validate_Layered_Names_Without_Application_Analysis(
        string projectName, string rootNamespace, string expectedField)
    {
        var diagnostics = await AnalyzerTestCompilation.Analyze(Compilation("public class Marker;"),
            new SourceKnownConventionAnalyzer(), AnalyzerTestCompilation.ConventionOptions(projectName, rootNamespace));
        if (expectedField.Length == 0) diagnostics.Should().BeEmpty();
        else diagnostics.Should().ContainSingle().Which.GetMessage().Should().Contain(expectedField);
    }

    [Fact]
    public async Task Application_Project_Should_Report_Missing_Compiler_Inputs_Without_Opt_In()
    {
        var compilation = Compilation("public class Marker;");
        var options = AnalyzerTestCompilation.ConventionOptions("Sample.Domain");
        var diagnostics = await AnalyzerTestCompilation.Analyze(compilation, new SourceKnownConventionAnalyzer(), options);
        diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNCONVENTIONINPUT001");
    }

    [Fact]
    public async Task Unresolved_Application_Interface_Return_Type_Should_Preserve_Independent_Diagnostics()
    {
        var library = Compilation("namespace Shared; public class LibraryMarker;").WithAssemblyName("Library");
        var application = Compilation("""
            namespace Shared { public class AppMarker; }
            namespace Sample.Application.Sales
            {
                public interface IReader { Shared.Missing Read(); }
            }
            """).WithAssemblyName("Sample.Application").AddReferences(library.ToMetadataReference());
        application.GetDiagnostics().Should().Contain(diagnostic => diagnostic.Id == "CS0234");
        var diagnostics = await application.WithAnalyzers([new SourceKnownConventionAnalyzer()],
            AnalyzerTestCompilation.ConventionOptions("Sample.Application")).GetAnalyzerDiagnosticsAsync();
        diagnostics.Should().NotContain(diagnostic => diagnostic.Id == "AD0001");
        diagnostics.Should().Contain(diagnostic => diagnostic.Id == "DRNCONVENTIONINPUT001");
    }

    [Fact]
    public async Task Standard_Diagnostic_Severity_Should_Suppress_Conventions_With_Invalid_Inputs()
    {
        var compilation = Compilation("""
            namespace Sample.Domain.QA;
            public class Payload : DRN.Framework.SharedKernel.Domain.Dto;
            """);
        var invalidInput = new RuleFile(ConventionInputs.FileName, "invalid convention input");
        var diagnostics = await AnalyzerTestCompilation.Analyze(ConventionTestDependencies.SuppressConventions(compilation),
            new SourceKnownConventionAnalyzer(), AnalyzerTestCompilation.ConventionOptions("Sample.Domain", files: invalidInput));
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task Source_Suppression_Should_Keep_Independent_Exception_Audit_Active()
    {
        var compilation = Compilation("""
            using System.Diagnostics.CodeAnalysis;
            namespace Sample.Domain.QA;
            [SuppressMessage("DRN.Conventions.Structure", "DRNSTRUCTURE001", Justification = "")]
            public class Thing;
            """, "Thing.cs");
        var fixture = ConventionTestDependencies.WithRequiredLayers(compilation, "Domain");
        var input = new RuleFile(ConventionInputs.FileName, """
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Reference("Inventory", Stage = "Complete")]
            [assembly: DRN.Conventions.Path("Thing.cs", LogicalPath = "Other/Things/Thing.cs")]
            [assembly: DRN.Conventions.Ownership("Sample.Domain.QA.Thing", Kind = "Entity")]
            """ + "\n" + ConventionTestDependencies.Serialize(fixture.Records));
        var options = AnalyzerTestCompilation.ConventionOptions("Sample.Domain", files: input);
        var diagnostics = await AnalyzerTestCompilation.Analyze(fixture.Compilation, new SourceKnownConventionAnalyzer(), options);
        diagnostics.Should().ContainSingle().Which.Id.Should().Be("DRNCONVENTIONEXCEPTION001");
    }

    [Fact]
    public async Task Missing_Reference_Inventory_Should_Not_Look_Complete()
    {
        var input = new RuleFile(ConventionInputs.FileName, "[assembly: DRN.Conventions.Version(\"1\")]");
        var diagnostics = await AnalyzerTestCompilation.Analyze(Compilation("public class Marker;"), new SourceKnownConventionAnalyzer(),
            AnalyzerTestCompilation.ConventionOptions("Sample.Domain", files: input));
        diagnostics.Should().ContainSingle().Which.GetMessage().Should().Contain("inventory provenance");
    }

    [Fact]
    public async Task Identical_Reference_Inventory_Records_Should_Be_Idempotent()
    {
        var fixture = ConventionTestDependencies.WithRequiredLayers(Compilation("namespace Sample.Domain.QA.Markers; public class Marker;"), "Domain");
        var input = new RuleFile(ConventionInputs.FileName, """
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Reference("Inventory", Stage = "Complete")]
            [assembly: DRN.Conventions.Reference("Inventory", Stage = "Complete")]
            """ + "\n" + ConventionTestDependencies.Serialize(fixture.Records));
        var diagnostics = await AnalyzerTestCompilation.Analyze(fixture.Compilation, new SourceKnownConventionAnalyzer(),
            AnalyzerTestCompilation.ConventionOptions("Sample.Domain", files: input));
        diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task Consecutive_Compilations_Should_Not_Retain_Inputs_Or_Diagnostics()
    {
        var analyzer = new SourceKnownConventionAnalyzer();
        var first = Compilation("public class First;");
        var options = AnalyzerTestCompilation.ConventionOptions("Sample.Domain");
        (await AnalyzerTestCompilation.Analyze(first, analyzer, options)).Should().ContainSingle();
        var second = ConventionTestDependencies.WithRequiredLayers(Compilation("namespace Sample.Domain.QA.Markers; public class Second;"), "Domain");
        var file = new RuleFile(ConventionInputs.FileName, """
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Reference("Inventory", Stage = "Complete")]
            """ + "\n" + ConventionTestDependencies.Serialize(second.Records));
        (await AnalyzerTestCompilation.Analyze(second.Compilation, analyzer, AnalyzerTestCompilation.ConventionOptions("Sample.Domain", files: file)))
            .Should().BeEmpty();
    }

    [Theory]
    [DataInline("source")]
    [DataInline("assembly")]
    [DataInline("reference-assembly")]
    public async Task Producer_Ownership_Should_Survive_Source_And_Emitted_Reference_Boundaries(string shape)
    {
        var producer = Compilation("""
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.ProjectName", "Sample.Domain")]
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.RootNamespace", "Sample.Domain")]
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.Ownership.Sample.Domain.QA.Customer.Subdomain", "Other")]
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.Ownership.Sample.Domain.QA.Customer.Kind", "Entity")]
            [assembly: System.Reflection.AssemblyMetadata("DRN.Conventions.Ownership.Sample.Domain.QA.Customer.Reason", "Preserve a published model namespace while retaining QA ownership.")]
            namespace Sample.Domain.QA;
            public class Customer : DRN.Framework.SharedKernel.Domain.SourceKnownEntity { public override DRN.Framework.SharedKernel.Domain.Dto ToDto() => new(this); }
            """).WithAssemblyName("Published.Domain");
        producer.AssertNoCompilerErrors();
        MetadataReference reference = shape switch
        {
            "source" => producer.ToMetadataReference(),
            "reference-assembly" => AnalyzerTestCompilation.EmitReference(producer, options: AnalyzerTestCompilation.ReferenceAssemblyOptions),
            "assembly" => AnalyzerTestCompilation.EmitReference(producer),
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
        var consumer = Compilation("""
            namespace Sample.Domain.Billing.Readers;
            public class Reader { public Sample.Domain.QA.Customer Read() => new(); }
            """, "Billing/Readers/Reader.cs").AddReferences(reference);
        consumer.AssertNoCompilerErrors();
        var fixture = ConventionTestDependencies.WithRequiredLayers(consumer, "Domain");
        var file = new RuleFile(ConventionInputs.FileName, """
            [assembly: DRN.Conventions.Version("1")]
            [assembly: DRN.Conventions.Reference("Inventory", Stage = "Complete")]
            [assembly: DRN.Conventions.Path("Billing/Readers/Reader.cs", LogicalPath = "Billing/Readers/Reader.cs")]
            """ + "\n" + ConventionTestDependencies.Serialize(fixture.Records));
        var diagnostics = await AnalyzerTestCompilation.Analyze(fixture.Compilation, new SourceKnownConventionAnalyzer(),
            AnalyzerTestCompilation.ConventionOptions("Sample.Domain", files: file));
        var diagnostic = diagnostics.Should().ContainSingle().Which;
        diagnostic.Id.Should().Be("DRNOWNERSHIP002");
        diagnostic.Severity.Should().Be(DiagnosticSeverity.Warning);
        diagnostic.Properties["Entity"].Should().Be("Sample.Domain.QA.Customer");
        diagnostic.Properties["Consumer"].Should().Be("M:Sample.Domain.Billing.Readers.Reader.Read");
        diagnostic.GetMessage().Should().Be("'Sample.Domain.Billing.Readers.Reader.Read()' in subdomain 'Billing' references entity 'Sample.Domain.QA.Customer' from 'QA'. Use the entity's identifier or a contract from 'QA'.");
        diagnostic.Location.SourceTree.Should().Be(consumer.SyntaxTrees.Single());
        diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan).Should().Be("Sample.Domain.QA.Customer");
    }

    [Fact]
    public async Task Excluded_Compiler_Inputs_Should_Report_Incompleteness_Without_Disabling_Independent_Rules()
    {
        var compilation = Compilation("""
            namespace Sample.Domain.QA;
            public class Payload : DRN.Framework.SharedKernel.Domain.Dto;
            """);
        var diagnostics = await AnalyzerTestCompilation.Analyze(compilation, new SourceKnownConventionAnalyzer(),
            AnalyzerTestCompilation.ConventionOptions("Sample.Domain"));
        diagnostics.Should().NotContain(item => item.Id == "AD0001");
        diagnostics.Where(item => item.Id == "DRNCONVENTIONINPUT001").Select(item => item.GetMessage()).Should().BeEquivalentTo(MissingInputMessages);
        var role = diagnostics.Where(item => item.Id == "DRNARCHITECTURE004").Should().ContainSingle().Which;
        role.GetMessage().Should().Be("Implementation 'Payload' (DTO) belongs to role 'Contract'.");
        role.Severity.Should().Be(DiagnosticSeverity.Warning);
        role.Location.SourceTree!.GetText().ToString(role.Location.SourceSpan).Should().Be("Payload");
    }

    [Fact]
    public async Task PreCanceled_Token_Should_Cancel_Convention_Analysis()
    {
        var compilation = Compilation("""
            namespace Sample.Domain.QA;
            public class Payload : DRN.Framework.SharedKernel.Domain.Dto;
            """);
        compilation.AssertNoCompilerErrors();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var act = async () => await compilation.WithAnalyzers([new SourceKnownConventionAnalyzer()],
            AnalyzerTestCompilation.ConventionOptions("Sample.Domain")).GetAnalyzerDiagnosticsAsync(cancellation.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
