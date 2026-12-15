using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DRN.Test.Analyzer.Tests;

public class ServiceRegistrationGeneratorTests
{
    private static readonly CSharpParseOptions Options = CSharpParseOptions.Default.WithFeatures(
        [new("InterceptorsNamespaces", "Other.Generated;DRN.Framework.Utils.DependencyInjection.Generated")]);

    private const string Module = """
        using Microsoft.Extensions.DependencyInjection;
        using DrnServiceContainer = DRN.Framework.Utils.DependencyInjection.DrnServiceContainer;
        using Scanner = DRN.Framework.Utils.DependencyInjection.ServiceCollectionExtensions;
        using static DRN.Framework.Utils.DependencyInjection.ServiceCollectionExtensions;

        public static class OrdersModule
        {
            public static DrnServiceContainer Register(IServiceCollection services) => services.AddServicesWithAttributes();
            public static DrnServiceContainer Static(IServiceCollection services) => Scanner.AddServicesWithAttributes(services);
            public static void Conditional(IServiceCollection services) => services?.AddServicesWithAttributes();
            public static DrnServiceContainer Qualified(IServiceCollection services) => DRN.Framework.Utils.DependencyInjection.ServiceCollectionExtensions.AddServicesWithAttributes(services);
            public static DrnServiceContainer Explicit(IServiceCollection services) => services.AddServicesWithAttributes(typeof(string).Assembly);
            public static DrnServiceContainer StaticExplicit(IServiceCollection services) => Scanner.AddServicesWithAttributes(services, typeof(string).Assembly);
            public static void Other(string unrelated) => unrelated.AddServicesWithAttributes();
            public static System.Func<DrnServiceContainer> Delegate(IServiceCollection services) => services.AddServicesWithAttributes;
        }

        public static class Lookalike
        {
            public static void AddServicesWithAttributes(this string unrelated) { }
        }
        """;

    [Theory]
    [DataInlineUnit("Other.Generated;DRN.Framework.Utils.DependencyInjection.Generated")]
    [DataInlineUnit(" Other.Generated ;DRN.Framework.Utils.DependencyInjection.Generated; ")]
    public void Only_Direct_Drn_Calls_Without_An_Assembly_Should_Bind_To_The_Consumer(string interceptorsNamespaces)
    {
        var options = CSharpParseOptions.Default.WithFeatures([new("InterceptorsNamespaces", interceptorsNamespaces)]);
        var input = Compile(options);
        var tree = input.SyntaxTrees.Single();
        var driver = CreateDriver(options).RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        diagnostics.Should().BeEmpty();
        AssertCleanEmit(output);

        var model = output.GetSemanticModel(tree);
        var calls = tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().ToArray();
        calls.Select(call => model.GetInterceptorMethod(call) != null).Should().Equal(true, true, true, true, false, false, false);
        var generated = driver.GetRunResult().GeneratedTrees.Should().ContainSingle().Which;
        var registration = generated.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
        var marker = registration.DescendantNodes().OfType<TypeOfExpressionSyntax>().Single();
        var generatedModel = output.GetSemanticModel(generated);
        generatedModel.GetTypeInfo(marker.Type).Type!.ContainingAssembly.Name.Should().Be("Orders.Infra");
        generatedModel.GetSymbolInfo(registration).Symbol!.Name.Should().Be("AddServicesWithAttributes");
        registration.ArgumentList.Arguments.Count.Should().Be(2);
    }

    [Fact]
    public void SharedKernel_Targets_Should_Enable_Interception_In_The_Utils_Project()
    {
        var interceptors = typeof(Framework.Utils.UtilsModule).Assembly.DefinedTypes
            .Where(type => type.Namespace == "DRN.Framework.Utils.DependencyInjection.Generated")
            .SelectMany(type => type.DeclaredMethods);

        interceptors.Should().Contain(method => method.ReturnType == typeof(Framework.Utils.DependencyInjection.DrnServiceContainer));
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit(" Other.Generated ; \n DRN.Framework.Utils.DependencyInjection.Generated \t ; ")]
    public void Missing_Or_Padded_Interceptor_Opt_In_Should_Keep_The_Runtime_Overload(string? interceptorsNamespaces)
    {
        var options = CSharpParseOptions.Default;
        if (interceptorsNamespaces != null)
            options = options.WithFeatures([new("InterceptorsNamespaces", interceptorsNamespaces)]);
        var driver = CreateDriver(options).RunGeneratorsAndUpdateCompilation(Compile(options), out var output, out var diagnostics);
        diagnostics.Should().BeEmpty();
        driver.GetRunResult().GeneratedTrees.Should().BeEmpty();
        AssertCleanEmit(output);
    }

    [Fact]
    public void CSharp10_Should_Skip_Interceptor_Generation_And_Emit_Cleanly()
    {
        var csharp10 = Options.WithLanguageVersion(LanguageVersion.CSharp10);
        var driver = CreateDriver(csharp10).RunGeneratorsAndUpdateCompilation(Compile(csharp10), out var output, out var diagnostics);
        diagnostics.Should().BeEmpty();
        driver.GetRunResult().GeneratedTrees.Should().BeEmpty();
        AssertCleanEmit(output);
    }

    [Fact]
    public void Generation_Should_Recover_From_Cancellation_And_Cache_Unchanged_Incremental_Steps()
    {
        var input = Compile(Options);
        GeneratorDriver driver = CreateDriver(Options, trackSteps: true);
        var canceled = new CancellationToken(canceled: true);
        Action run = () => driver.RunGenerators(input, canceled);
        run.Should().Throw<OperationCanceledException>();

        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        diagnostics.Should().BeEmpty();
        AssertCleanEmit(output);
        var original = driver.GetRunResult().GeneratedTrees.Single().ToString();

        driver = driver.RunGenerators(input);
        var rerunSteps = driver.GetRunResult().Results.Single().TrackedSteps;
        rerunSteps[ServiceRegistrationGenerator.LocationStepName].SelectMany(step => step.Outputs)
            .Should().HaveCount(4).And.OnlyContain(item => item.Reason == IncrementalStepRunReason.Cached);
        rerunSteps[ServiceRegistrationGenerator.SourceStepName].SelectMany(step => step.Outputs)
            .Should().ContainSingle().Which.Reason.Should().Be(IncrementalStepRunReason.Cached);

        var unrelated = CSharpSyntaxTree.ParseText("class Unrelated { }", Options, "Unrelated.cs");
        input = input.AddSyntaxTrees(unrelated);
        driver = driver.RunGenerators(input);
        driver.GetRunResult().GeneratedTrees.Single().ToString().Should().Be(original);
        var addedSteps = driver.GetRunResult().Results.Single().TrackedSteps;
        addedSteps[ServiceRegistrationGenerator.LocationStepName].SelectMany(step => step.Outputs)
            .Should().HaveCount(4).And.OnlyContain(item => item.Reason == IncrementalStepRunReason.Cached || item.Reason == IncrementalStepRunReason.Unchanged);
        addedSteps[ServiceRegistrationGenerator.SourceStepName].SelectMany(step => step.Outputs)
            .Should().ContainSingle().Which.Reason.Should().Be(IncrementalStepRunReason.Cached);

        var editedUnrelated = CSharpSyntaxTree.ParseText("class Unrelated { public int Value => 1; }", Options, "Unrelated.cs");
        input = input.ReplaceSyntaxTree(unrelated, editedUnrelated);
        driver = driver.RunGenerators(input);
        driver.GetRunResult().GeneratedTrees.Single().ToString().Should().Be(original);
        var editedUnrelatedSteps = driver.GetRunResult().Results.Single().TrackedSteps;
        editedUnrelatedSteps[ServiceRegistrationGenerator.LocationStepName].SelectMany(step => step.Outputs)
            .Should().HaveCount(4).And.OnlyContain(item => item.Reason == IncrementalStepRunReason.Cached || item.Reason == IncrementalStepRunReason.Unchanged);
        editedUnrelatedSteps[ServiceRegistrationGenerator.SourceStepName].SelectMany(step => step.Outputs)
            .Should().ContainSingle().Which.Reason.Should().Be(IncrementalStepRunReason.Cached);

        var module = input.SyntaxTrees.First();
        var edited = CSharpSyntaxTree.ParseText("\n" + Module, Options, module.FilePath);
        input = input.ReplaceSyntaxTree(module, edited);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out output, out diagnostics);
        diagnostics.Should().BeEmpty();
        driver.GetRunResult().GeneratedTrees.Single().ToString().Should().NotBe(original);
        driver.GetRunResult().Results.Single().TrackedSteps[ServiceRegistrationGenerator.SourceStepName]
            .SelectMany(step => step.Outputs)
            .Should().ContainSingle().Which.Reason.Should().Be(IncrementalStepRunReason.Modified);
        AssertCleanEmit(output);

        driver = driver.RunGenerators(input.RemoveSyntaxTrees(edited));
        driver.GetRunResult().GeneratedTrees.Should().BeEmpty();
    }

    [Fact]
    public void Generated_Source_Should_Be_Byte_Identical_Across_Syntax_Tree_Orderings()
    {
        const string alpha = """
            using Microsoft.Extensions.DependencyInjection;
            using DRN.Framework.Utils.DependencyInjection;

            public static class AlphaModule
            {
                public static DrnServiceContainer Register(IServiceCollection services) => services.AddServicesWithAttributes();
            }
            """;
        const string beta = """
            using Microsoft.Extensions.DependencyInjection;
            using DRN.Framework.Utils.DependencyInjection;

            public static class BetaModule
            {
                public static DrnServiceContainer Register(IServiceCollection services) => services.AddServicesWithAttributes();
            }
            """;

        var alphaTree = CSharpSyntaxTree.ParseText(alpha, Options, "AlphaModule.cs");
        var betaTree = CSharpSyntaxTree.ParseText(beta, Options, "BetaModule.cs");
        var firstInput = CSharpCompilation.Create("Orders.Infra", [alphaTree, betaTree],
            AnalyzerTestCompilation.HostingReferences, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var secondInput = CSharpCompilation.Create("Orders.Infra", [betaTree, alphaTree],
            AnalyzerTestCompilation.HostingReferences, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var firstDriver = CreateDriver(Options).RunGeneratorsAndUpdateCompilation(firstInput, out var firstOutput, out var firstDiagnostics);
        var secondDriver = CreateDriver(Options).RunGeneratorsAndUpdateCompilation(secondInput, out var secondOutput, out var secondDiagnostics);

        firstDiagnostics.Should().BeEmpty();
        secondDiagnostics.Should().BeEmpty();
        AssertCleanEmit(firstOutput);
        AssertCleanEmit(secondOutput);

        var firstSource = firstDriver.GetRunResult().GeneratedTrees.Single().ToString();
        var secondSource = secondDriver.GetRunResult().GeneratedTrees.Single().ToString();
        firstSource.Should().Be(secondSource);
    }

    private static CSharpCompilation Compile(CSharpParseOptions options) =>
        CSharpCompilation.Create("Orders.Infra", [CSharpSyntaxTree.ParseText(Module, options, "OrdersModule.cs")],
            AnalyzerTestCompilation.HostingReferences, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private static CSharpGeneratorDriver CreateDriver(CSharpParseOptions options, bool trackSteps = false) =>
        CSharpGeneratorDriver.Create(
            [new ServiceRegistrationGenerator().AsSourceGenerator()],
            parseOptions: options,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: trackSteps));

    private static void AssertCleanEmit(Compilation compilation)
    {
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        result.Diagnostics.Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning).Should().BeEmpty();
        result.Success.Should().BeTrue();
    }
}
