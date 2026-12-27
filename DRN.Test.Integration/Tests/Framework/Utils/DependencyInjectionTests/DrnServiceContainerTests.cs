using DRN.Framework.Utils.Time;
using DRN.Nexus.Application;
using DRN.Nexus.Infra;
using DRN.Test.Integration.Tests.Framework.Utils.DependencyInjectionTests.Models;
using Sample.Application;
using Sample.Infra;

namespace DRN.Test.Integration.Tests.Framework.Utils.DependencyInjectionTests;

public class DrnServiceContainerTests
{
    [Theory]
    [DataInline]
    public void Default_Utils_Substitutes_Should_Keep_Their_Declared_Lifetime_Across_Builds(
        DrnTestContext context, IDateTimeProvider substitute)
    {
        for (var build = 0; build < 2; build++)
        {
            var provider = context.BuildServiceProvider();
            context.ServiceCollection.Single(d => d.ServiceType == typeof(IDateTimeProvider)).Lifetime.Should().Be(ServiceLifetime.Singleton);
            provider.GetRequiredService<IDateTimeProvider>().Should().BeSameAs(substitute);
        }
    }

    [Theory]
    [DataInline]
    public async Task Services_Marked_By_Lifetime_Attributes_Should_Be_Added_To_ServiceProvider(DrnTestContext context)
    {
        context.ServiceCollection.AddTestModule();
        var containers = context.GetServices<DrnServiceContainer>().ToArray();
        var utilsAssemblyContainer = containers.Single(c => c.Assembly == typeof(IAppSettings).Assembly);
        _ = utilsAssemblyContainer.LifetimeAttributes.Single(l =>
            l.ServiceType == typeof(IAppSettings) && l.ImplementationType == typeof(AppSettings) && l.ServiceLifetime == ServiceLifetime.Singleton);

        context.GetRequiredService<Dependent>();
        context.GetRequiredKeyedService<IKeyed>(1);
        context.GetRequiredKeyedService<IKeyed>(2);
        context.GetRequiredKeyedService<IKeyed>("A");
        context.GetRequiredKeyedService<IKeyed>("B");
        context.GetKeyedServices<IKeyed>("Multiple").Count().Should().Be(2);
        context.GetRequiredKeyedService<IKeyed>(Keyed.First);
        context.GetRequiredKeyedService<IKeyed>(Keyed.Second);
        context.GetServices<IMultiple>().ToArray().Length.Should().Be(2);

        await context.ValidateServicesAsync();
    }

    [Theory]
    [DataInline]
    public async Task Service_Provider_Should_Throw_Exception_When_Service_Is_Not_Resolvable(DrnTestContext context)
    {
        context.ServiceCollection.AddTestModule();
        context.ServiceCollection.RemoveAll<IIndependent>();

        var action = context.ValidateServicesAsync;
        await action.Should().ThrowAsync<InvalidOperationException>();
    }

    [Theory]
    [DataInline]
    public async Task Service_Provider_Should_Throw_Exception_When_Keyed_Service_Is_Not_Resolvable(DrnTestContext context)
    {
        context.ServiceCollection.AddTestModule();
        context.ServiceCollection.RemoveAll<IKeyedDependency>();

        var action = context.ValidateServicesAsync;
        await action.Should().ThrowAsync<InvalidOperationException>();
    }

    [Theory]
    [DataInline]
    public async Task Service_Provider_Should_Throw_Exception_When_One_Of_Multiple_Services_Is_Not_Resolvable(DrnTestContext context)
    {
        context.ServiceCollection.AddTestModule();
        context.ServiceCollection.RemoveAll<IMultipleIndependent>();

        var action = context.ValidateServicesAsync;
        await action.Should().ThrowAsync<InvalidOperationException>();
    }

    [Theory]
    [DataInline]
    public async Task Validate_Sample_Dependencies(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleApplicationServices();
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.ApplyMigrationsAsync();
        await context.ValidateServicesAsync();
    }

    [Theory]
    [DataInline]
    public async Task Validate_Nexus_Dependencies(DrnTestContext context)
    {
        context.ServiceCollection.AddNexusApplicationServices();
        context.ServiceCollection.AddNexusInfraServices();
        await context.ContainerContext.Postgres.ApplyMigrationsAsync();
        await context.ValidateServicesAsync();
    }
}
