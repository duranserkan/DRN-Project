using DRN.Framework.Hosting.DrnProgram;
using DRN.Test.Utils.Hosting;

namespace DRN.Test.Unit.Tests.Framework.Hosting.DrnProgram;

public class DrnProgramActionsTests
{
    [Fact]
    public void Discovery_Should_Create_The_Only_Valid_Implementation()
    {
        var assembly = AssemblyWith(typeof(DrnProgramActions), typeof(string), typeof(OpenGenericActions<int>));

        assembly.CreateSubType<DrnProgramActions>().Should().BeOfType<OpenGenericActions<int>>();
    }

    [Fact]
    public void Discovery_Should_Return_Null_When_No_Implementation_Exists()
    {
        AssemblyWith(typeof(DrnProgramActions), typeof(string)).CreateSubType<DrnProgramActions>().Should().BeNull();
        typeof(DrnProgramActions).Assembly.CreateSubType<DrnProgramActions>().Should().BeNull();
        ((Assembly?)null).CreateSubType<DrnProgramActions>().Should().BeNull();
    }

    [Theory]
    [DataInlineUnit(typeof(AbstractActions))]
    [DataInlineUnit(typeof(OpenGenericActions<>))]
    [DataInlineUnit(typeof(PrivateConstructorActions))]
    [DataInlineUnit(typeof(ProtectedConstructorActions))]
    [DataInlineUnit(typeof(ParameterizedActions))]
    [DataInlineUnit(typeof(ThrowingConstructorActions))]
    public void Discovery_Should_Skip_Unconstructible_Types(Type invalidType)
    {
        AssemblyWith(invalidType).CreateSubType<DrnProgramActions>().Should().BeNull();
        AssemblyWith(invalidType, typeof(OpenGenericActions<int>)).CreateSubType<DrnProgramActions>()
            .Should().BeOfType<OpenGenericActions<int>>();
    }

    [Fact]
    public void Discovery_Should_Reject_Multiple_Constructible_Implementations()
    {
        var assembly = AssemblyWith(typeof(OpenGenericActions<int>), typeof(OpenGenericActions<string>), typeof(ParameterizedActions));

        var discover = () => assembly.CreateSubType<DrnProgramActions>();

        discover.Should().ThrowExactly<InvalidOperationException>();
    }

    [Fact]
    public void Discovery_Should_Propagate_Assembly_Enumeration_Failures()
    {
        var assembly = Substitute.For<Assembly>();
        var failure = new ReflectionTypeLoadException([], []);
        assembly.GetTypes().Returns(_ => throw failure);

        var discover = () => assembly.CreateSubType<DrnProgramActions>();

        discover.Should().ThrowExactly<ReflectionTypeLoadException>().Which.Should().BeSameAs(failure);
    }

    [Fact]
    public async Task Default_Hooks_Should_Complete_Without_Customization()
    {
        var actions = new OpenGenericActions<int>();
        var program = new TemporaryLifecycleProgram();
        using var settings = SettingsProvider.Development();
        var log = Substitute.For<IScopedLog>();

        var invokeDefaultHooks = async () =>
        {
            await actions.ApplicationBuilderCreatedAsync(program, null!, settings, log);
            await actions.ApplicationBuiltAsync(program, null!, settings, log);
            await actions.ApplicationValidatedAsync(program, null!, settings, log);
        };

        await invokeDefaultHooks.Should().NotThrowAsync();
    }

    private static Assembly AssemblyWith(params Type[] types)
    {
        var assembly = Substitute.For<Assembly>();
        assembly.GetTypes().Returns(types);
        return assembly;
    }

    public abstract class AbstractActions : DrnProgramActions;
    // Only the synthetic assemblies should expose constructible actions to host discovery.
    public sealed class OpenGenericActions<T> : DrnProgramActions;
    public sealed class ParameterizedActions(string value) : DrnProgramActions
    {
        public string Value { get; } = value;
    }

    public sealed class PrivateConstructorActions : DrnProgramActions
    {
        private PrivateConstructorActions() { }
    }

    public class ProtectedConstructorActions : DrnProgramActions
    {
        protected ProtectedConstructorActions() { }
    }

    public sealed class ThrowingConstructorActions : DrnProgramActions
    {
        public ThrowingConstructorActions() => throw new InvalidOperationException("Constructor failure");
    }
}
