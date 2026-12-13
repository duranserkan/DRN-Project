using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DRN.Test.Analyzer.Tests;

public class ServiceRegistrationGeneratorTests
{
    private static readonly CSharpParseOptions Options = CSharpParseOptions.Default.WithFeatures(
        [new("InterceptorsNamespaces", "Other.Generated;DRN.Framework.Utils.DependencyInjection.Generated")]);

    private const string Module = """
        using Microsoft.Extensions.DependencyInjection;
        using DRN.Framework.Utils.DependencyInjection;
        using Scanner = DRN.Framework.Utils.DependencyInjection.ServiceCollectionExtensions;

        public static class OrdersModule
        {
            public static DrnServiceContainer Register(IServiceCollection services) => services.AddServicesWithAttributes();
            public static DrnServiceContainer Static(IServiceCollection services) => Scanner.AddServicesWithAttributes(services);
            public static void Conditional(IServiceCollection services) => services?.AddServicesWithAttributes();
            public static DrnServiceContainer Explicit(IServiceCollection services) => services.AddServicesWithAttributes(typeof(string).Assembly);
            public static void Other(string unrelated) => unrelated.AddServicesWithAttributes();
            public static System.Func<DrnServiceContainer> Delegate(IServiceCollection services) => services.AddServicesWithAttributes;
        }

        public static class Lookalike
        {
            public static void AddServicesWithAttributes(this string unrelated) { }
        }
        """;

    [Fact]
    public void Only_Direct_Drn_Calls_Without_An_Assembly_Should_Bind_To_The_Consumer()
    {
        var input = Compile(Options);
        var tree = input.SyntaxTrees.Single();
        var driver = CreateDriver(Options).RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        diagnostics.Should().BeEmpty();
        AnalyzerTestCompilation.EmitReference(output);

        var model = output.GetSemanticModel(tree);
        var calls = tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().ToArray();
        calls.Select(call => model.GetInterceptorMethod(call) != null).Should().Equal(true, true, true, false, false);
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

    [Fact]
    public void Missing_Interceptor_Opt_In_Should_Keep_The_Runtime_Overload()
    {
        var options = CSharpParseOptions.Default;
        var driver = CreateDriver(options).RunGeneratorsAndUpdateCompilation(Compile(options), out var output, out var diagnostics);
        diagnostics.Should().BeEmpty();
        driver.GetRunResult().GeneratedTrees.Should().BeEmpty();
        output.AssertNoCompilerErrors();
    }

    [Fact]
    public void Generation_Should_Recover_From_Cancellation_And_Track_Only_Current_Calls()
    {
        var input = Compile(Options);
        var driver = CreateDriver(Options);
        var canceled = new CancellationToken(canceled: true);
        Action run = () => driver.RunGenerators(input, canceled);
        run.Should().Throw<OperationCanceledException>();

        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out var diagnostics);
        diagnostics.Should().BeEmpty();
        output.AssertNoCompilerErrors();
        var original = driver.GetRunResult().GeneratedTrees.Single().ToString();

        var unrelated = CSharpSyntaxTree.ParseText("class Unrelated { }", Options, "Unrelated.cs");
        input = input.AddSyntaxTrees(unrelated);
        driver = driver.RunGenerators(input);
        driver.GetRunResult().GeneratedTrees.Single().ToString().Should().Be(original);

        var module = input.SyntaxTrees.First();
        var edited = CSharpSyntaxTree.ParseText("\n" + Module, Options, module.FilePath);
        input = input.ReplaceSyntaxTree(module, edited);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out output, out diagnostics);
        diagnostics.Should().BeEmpty();
        driver.GetRunResult().GeneratedTrees.Single().ToString().Should().NotBe(original);
        AnalyzerTestCompilation.EmitReference(output);

        driver = driver.RunGenerators(input.RemoveSyntaxTrees(edited));
        driver.GetRunResult().GeneratedTrees.Should().BeEmpty();
    }

    private static CSharpCompilation Compile(CSharpParseOptions options) =>
        CSharpCompilation.Create("Orders.Infra", [CSharpSyntaxTree.ParseText(Module, options, "OrdersModule.cs")],
            AnalyzerTestCompilation.HostingReferences, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private static GeneratorDriver CreateDriver(CSharpParseOptions options) =>
        CSharpGeneratorDriver.Create([new ServiceRegistrationGenerator().AsSourceGenerator()], parseOptions: options);
}
