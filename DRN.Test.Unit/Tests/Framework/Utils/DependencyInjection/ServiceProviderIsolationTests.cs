using DRN.Framework.Utils.Time;

namespace DRN.Test.Unit.Tests.Framework.Utils.DependencyInjection;

public class ServiceProviderIsolationTests
{
    [Fact]
    public void Default_Mode_Should_Preserve_An_Existing_Service_And_Add_Should_Append()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IProviderValidationProbe, FirstValidProbe>();
        var fallback = new ScopedAttribute<IProviderValidationProbe> { ImplementationType = typeof(InvalidProbe) };
        var additional = new TransientAttribute<IProviderValidationProbe>(RegistrationMode.Add)
        {
            ImplementationType = typeof(SecondValidProbe)
        };
        var container = new DrnServiceContainer(typeof(ServiceProviderIsolationTests).Assembly, [fallback, additional], serviceRegistrationTypes: []);

        container.AddServices(services);

        fallback.Mode.Should().Be(RegistrationMode.TryAdd);
        services.Where(d => d.ServiceType == typeof(IProviderValidationProbe)).Select(d => d.ImplementationType)
            .Should().Equal(typeof(FirstValidProbe), typeof(SecondValidProbe));
    }

    [Fact]
    public void Unknown_Mode_Should_Reject_Registration()
    {
        var invalid = new ScopedAttribute<IProviderValidationProbe>((RegistrationMode)99)
        {
            ImplementationType = typeof(FirstValidProbe)
        };
        var container = new DrnServiceContainer(typeof(ServiceProviderIsolationTests).Assembly, [invalid], serviceRegistrationTypes: []);
        var register = () => container.AddServices(new ServiceCollection());

        register.Should().ThrowExactly<ConfigurationException>().WithMessage("*Unknown registration mode*");
    }

    [Fact]
    public void Replace_Should_Remove_Only_The_First_Match_And_Append_The_New_Service()
    {
        var assembly = Substitute.For<Assembly>();
        assembly.GetTypes().Returns([typeof(ReplacementProbe)]);
        var services = new ServiceCollection();
        services.AddSingleton<IProviderValidationProbe, FirstValidProbe>();
        services.AddSingleton<IProviderValidationProbe, SecondValidProbe>();

        services.AddServicesWithAttributes(assembly);

        var registrations = services.Where(d => d.ServiceType == typeof(IProviderValidationProbe)).ToArray();
        registrations.Select(d => d.ImplementationType).Should().Equal(typeof(SecondValidProbe), typeof(ReplacementProbe));
        registrations[1].Lifetime.Should().Be(ServiceLifetime.Scoped);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public void Replace_Should_Add_Or_Replace_Only_The_Selected_Key(bool hasMatch)
    {
        var assembly = Substitute.For<Assembly>();
        assembly.GetTypes().Returns([typeof(KeyedReplacementProbe)]);
        var services = new ServiceCollection();
        services.AddSingleton<IProviderValidationProbe, FirstValidProbe>();
        services.AddKeyedSingleton<IProviderValidationProbe, SecondValidProbe>("other");
        if (hasMatch)
            services.AddKeyedSingleton<IProviderValidationProbe, FirstValidProbe>("selected");

        services.AddServicesWithAttributes(assembly);

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IProviderValidationProbe>().Should().BeOfType<FirstValidProbe>();
        provider.GetRequiredKeyedService<IProviderValidationProbe>("other").Should().BeOfType<SecondValidProbe>();
        provider.GetKeyedServices<IProviderValidationProbe>("selected").Should().ContainSingle()
            .Which.Should().BeOfType<KeyedReplacementProbe>();
    }

    [Fact]
    public void AddServicesWithAttributes_Should_Isolate_Containers_Between_Service_Collections()
    {
        var assembly = typeof(AppSettings).Assembly;
        var firstServices = new ServiceCollection();
        var secondServices = new ServiceCollection();

        var firstContainer = firstServices.AddServicesWithAttributes(assembly);
        var repeatedFirstContainer = firstServices.AddServicesWithAttributes(assembly);
        var secondContainer = secondServices.AddServicesWithAttributes(assembly);

        repeatedFirstContainer.Should().BeSameAs(firstContainer);
        secondContainer.Should().NotBeSameAs(firstContainer);
        secondContainer.LifetimeAttributes[0].Should().NotBeSameAs(firstContainer.LifetimeAttributes[0]);
        secondContainer.AttributeSpecifiedModules.Should().NotBeSameAs(firstContainer.AttributeSpecifiedModules);
        firstServices.Count(descriptor =>
                descriptor.ServiceType == typeof(DrnServiceContainer) &&
                descriptor.ImplementationInstance is DrnServiceContainer container &&
                ReferenceEquals(container.Assembly, assembly))
            .Should().Be(1);
    }

    [Fact]
    public async Task ValidateServicesAddedByAttributesAsync_Should_Validate_Each_Service_Provider()
    {
        using var firstProvider = CreateProvider(typeof(FirstValidProbe), typeof(SecondValidProbe));
        using var secondProvider = CreateProvider(typeof(FirstValidProbe), typeof(InvalidProbe));

        await firstProvider.ValidateServicesAddedByAttributesAsync();
        Func<Task> validation = () => secondProvider.ValidateServicesAddedByAttributesAsync();

        await validation.Should().ThrowAsync<InvalidOperationException>();
    }

    [Theory]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, true)]
    [DataInlineUnit(false, false)]
    [DataInlineUnit(true, false)]
    public async Task Validation_Should_Check_Only_Surviving_Replacements(bool keyed, bool invalidSurvives)
    {
        var services = CreateServices();
        var key = keyed ? "selected" : null;
        var first = new LifetimeAttribute<IProviderValidationProbe>(ServiceLifetime.Transient, RegistrationMode.Replace, key)
        {
            ImplementationType = typeof(InvalidProbe)
        };
        var second = new LifetimeAttribute<IProviderValidationProbe>(ServiceLifetime.Transient, RegistrationMode.Replace, key)
        {
            ImplementationType = typeof(SecondValidProbe)
        };
        if (invalidSurvives)
        {
            services.AddKeyedSingleton<IProviderValidationProbe, FirstValidProbe>(key);
            services.AddKeyedSingleton<IProviderValidationProbe, SecondValidProbe>(key);
        }

        var container = new DrnServiceContainer(typeof(ServiceProviderIsolationTests).Assembly, [first, second], serviceRegistrationTypes: []);
        container.AddServices(services);
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredKeyedService<IProviderValidationProbe>(key).Should().BeOfType<SecondValidProbe>();

        Func<Task> validate = () => provider.ValidateServicesAddedByAttributesAsync();
        if (invalidSurvives)
            await validate.Should().ThrowAsync<InvalidOperationException>().WithMessage("*IMissingProbeDependency*");
        else
            await validate();
    }

    [Theory]
    [DataInlineUnit(null, false)]
    [DataInlineUnit(null, true)]
    [DataInlineUnit("selected", false)]
    [DataInlineUnit("selected", true)]
    public async Task Validation_Should_Reject_A_Missing_Replacement(string? key, bool explicitCollection)
    {
        var services = CreateServices();
        var replacement = new LifetimeAttribute<IProviderValidationProbe>(ServiceLifetime.Scoped, RegistrationMode.Replace, key)
        {
            ImplementationType = typeof(ReplacementProbe)
        };
        var container = new DrnServiceContainer(typeof(ServiceProviderIsolationTests).Assembly, [replacement], serviceRegistrationTypes: []);
        container.AddServices(services);
        if (key != null)
            services.RemoveAllKeyed<IProviderValidationProbe>(key);
        else
            services.RemoveAll<IProviderValidationProbe>();
        if (explicitCollection)
            services.AddKeyedSingleton<IEnumerable<IProviderValidationProbe>>(key, [new FirstValidProbe()]);

        using var provider = services.BuildServiceProvider();
        Func<Task> validate = () => provider.ValidateServicesAddedByAttributesAsync();
        await validate.Should().ThrowAsync<InvalidOperationException>().WithMessage("*IProviderValidationProbe*");
    }

    [Theory]
    [DataInlineUnit(RegistrationMode.Add, false)]
    [DataInlineUnit(RegistrationMode.Add, true)]
    [DataInlineUnit(RegistrationMode.Replace, false)]
    [DataInlineUnit(RegistrationMode.Replace, true)]
    public async Task An_Explicit_Collection_Should_Not_Hide_A_Broken_Direct_Service(RegistrationMode mode, bool keyed)
    {
        var services = CreateServices();
        var key = keyed ? "selected" : null;
        var registration = new LifetimeAttribute<IProviderValidationProbe>(ServiceLifetime.Transient, mode, key)
        {
            ImplementationType = typeof(InvalidProbe)
        };
        var container = new DrnServiceContainer(typeof(ServiceProviderIsolationTests).Assembly, [registration], serviceRegistrationTypes: []);
        container.AddServices(services);
        services.AddKeyedSingleton<IEnumerable<IProviderValidationProbe>>(key, [new FirstValidProbe()]);

        using var provider = services.BuildServiceProvider();
        provider.GetKeyedServices<IProviderValidationProbe>(key).Should().ContainSingle().Which.Should().BeOfType<FirstValidProbe>();
        Func<Task> validate = () => provider.ValidateServicesAddedByAttributesAsync();
        await validate.Should().ThrowAsync<InvalidOperationException>().WithMessage("*IMissingProbeDependency*");
    }

    [Theory]
    [DataInlineUnit(null, true)]
    [DataInlineUnit(null, false)]
    [DataInlineUnit("selected", true)]
    [DataInlineUnit("selected", false)]
    public async Task An_Explicit_Collection_Should_Reject_Null_Results_And_Elements(string? key, bool nullCollection)
    {
        var services = CreateServices();
        var registration = new LifetimeAttribute<IProviderValidationProbe>(ServiceLifetime.Transient, RegistrationMode.Add, key)
        {
            ImplementationType = typeof(FirstValidProbe)
        };
        var container = new DrnServiceContainer(typeof(ServiceProviderIsolationTests).Assembly, [registration], serviceRegistrationTypes: []);
        container.AddServices(services);
        var calls = 0;
        services.AddKeyedTransient<IEnumerable<IProviderValidationProbe>>(key, (_, _) =>
        {
            calls++;
            return nullCollection ? null! : [new FirstValidProbe(), null!];
        });

        using var provider = services.BuildServiceProvider();
        Func<Task> validate = () => provider.ValidateServicesAddedByAttributesAsync();
        await validate.Should().ThrowExactlyAsync<ConfigurationException>().WithMessage("*IProviderValidationProbe*returned null*");
        calls.Should().Be(1);
    }

    [Theory]
    [DataInlineUnit(RegistrationMode.Add, null, false, false)]
    [DataInlineUnit(RegistrationMode.Add, null, true, false)]
    [DataInlineUnit(RegistrationMode.Add, "selected", false, false)]
    [DataInlineUnit(RegistrationMode.Add, "selected", true, false)]
    [DataInlineUnit(RegistrationMode.Replace, null, false, false)]
    [DataInlineUnit(RegistrationMode.Replace, null, true, false)]
    [DataInlineUnit(RegistrationMode.Replace, "selected", false, false)]
    [DataInlineUnit(RegistrationMode.Replace, "selected", true, false)]
    [DataInlineUnit(RegistrationMode.Add, null, true, true)]
    [DataInlineUnit(RegistrationMode.Replace, "selected", false, true)]
    public async Task Mixed_Modes_Should_Validate_Once_And_Reject_Null_Regardless_Of_Order(
        RegistrationMode mode, string? key, bool tryAddFirst, bool explicitCollection)
    {
        var services = CreateServices();
        var fallback = new LifetimeAttribute<IProviderValidationProbe>(ServiceLifetime.Transient, RegistrationMode.TryAdd, key)
        {
            ImplementationType = typeof(FirstValidProbe)
        };
        var registration = new LifetimeAttribute<IProviderValidationProbe>(ServiceLifetime.Transient, mode, key)
        {
            ImplementationType = typeof(SecondValidProbe)
        };
        LifetimeAttribute[] attributes = tryAddFirst ? [fallback, registration] : [registration, fallback];
        var container = new DrnServiceContainer(typeof(ServiceProviderIsolationTests).Assembly, attributes, serviceRegistrationTypes: []);
        container.AddServices(services);
        if (explicitCollection)
            services.AddKeyedSingleton<IEnumerable<IProviderValidationProbe>>(key, [new FirstValidProbe()]);

        var calls = 0;
        IProviderValidationProbe? result = new FirstValidProbe();
        services.AddKeyedTransient<IProviderValidationProbe>(key, (_, _) =>
        {
            calls++;
            return result!;
        });

        using var provider = services.BuildServiceProvider();
        await provider.ValidateServicesAddedByAttributesAsync();
        calls.Should().Be(1);

        result = null;
        Func<Task> validate = () => provider.ValidateServicesAddedByAttributesAsync();
        await validate.Should().ThrowExactlyAsync<ConfigurationException>().WithMessage("*IProviderValidationProbe*returned null*");
        calls.Should().Be(2);
    }

    [Theory]
    [DataInlineUnit(RegistrationMode.Add)]
    [DataInlineUnit(RegistrationMode.Replace)]
    public async Task Validation_Should_Check_Each_Service_Key_Independently(RegistrationMode mode)
    {
        var services = CreateServices();
        var other = new SingletonWithKeyAttribute<IProviderValidationProbe>("other", mode) { ImplementationType = typeof(FirstValidProbe) };
        var selected = new SingletonWithKeyAttribute<IProviderValidationProbe>("selected", mode) { ImplementationType = typeof(SecondValidProbe) };
        if (mode == RegistrationMode.Replace)
            services.AddKeyedSingleton<IProviderValidationProbe, FirstValidProbe>("selected");
        services.AddKeyedSingleton<IProviderValidationProbe, InvalidProbe>("selected");
        var container = new DrnServiceContainer(typeof(ServiceProviderIsolationTests).Assembly, [other, selected], serviceRegistrationTypes: []);
        container.AddServices(services);

        using var provider = services.BuildServiceProvider();
        Func<Task> validate = () => provider.ValidateServicesAddedByAttributesAsync();
        await validate.Should().ThrowAsync<InvalidOperationException>().WithMessage("*IMissingProbeDependency*");
    }

    [Fact]
    public async Task Validation_Should_Await_Disposal_Of_An_Earlier_Keyed_Implementation()
    {
        var services = CreateServices();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new AsyncDisposableProbe(release.Task);
        services.AddKeyedScoped<IProviderValidationProbe>("selected", (_, _) => probe);
        var additional = new ScopedWithKeyAttribute<IProviderValidationProbe>("selected", RegistrationMode.Add)
        {
            ImplementationType = typeof(SecondValidProbe)
        };
        var container = new DrnServiceContainer(typeof(ServiceProviderIsolationTests).Assembly, [additional], serviceRegistrationTypes: []);
        container.AddServices(services);
        await using var provider = services.BuildServiceProvider();

        var validation = provider.ValidateServicesAddedByAttributesAsync();
        var completedBeforeDisposal = validation.IsCompleted;
        release.SetResult();
        await validation;

        completedBeforeDisposal.Should().BeFalse();
        probe.DisposeCount.Should().Be(1);
    }

    [Theory]
    [DataInlineUnit(RegistrationMode.Add, false)]
    [DataInlineUnit(RegistrationMode.Add, true)]
    [DataInlineUnit(RegistrationMode.Replace, false)]
    [DataInlineUnit(RegistrationMode.Replace, true)]
    public async Task Validation_Should_Reject_Null_Factory_Results_Among_Valid_Services(RegistrationMode mode, bool keyed)
    {
        var services = CreateServices();
        var key = keyed ? "selected" : null;
        if (mode == RegistrationMode.Replace)
        {
            services.AddKeyedSingleton<IProviderValidationProbe, FirstValidProbe>(key);
            services.AddKeyedScoped<IProviderValidationProbe>(key, (_, _) => null!);
        }

        var registration = new LifetimeAttribute<IProviderValidationProbe>(ServiceLifetime.Scoped, mode, key)
        {
            ImplementationType = typeof(SecondValidProbe)
        };
        var container = new DrnServiceContainer(typeof(ServiceProviderIsolationTests).Assembly, [registration], serviceRegistrationTypes: []);
        container.AddServices(services);
        if (mode == RegistrationMode.Add)
            services.AddKeyedScoped<IProviderValidationProbe>(key, (_, _) => null!);

        using var provider = services.BuildServiceProvider();
        Func<Task> validate = () => provider.ValidateServicesAddedByAttributesAsync();
        await validate.Should().ThrowExactlyAsync<ConfigurationException>().WithMessage("*IProviderValidationProbe*returned null*");
    }

    [Theory]
    [DataInlineUnit(RegistrationMode.TryAdd)]
    [DataInlineUnit(RegistrationMode.Add)]
    public void Substitutes_Should_Follow_The_Replacement_And_Leave_Keyed_Services_Alone(
        DrnTestContextUnit context, RegistrationMode initialMode, IProviderValidationProbe substitute)
    {
        var services = context.ServiceCollection;
        services.AddSingleton<DrnServiceContainerCollection>();
        var original = new SingletonAttribute<IProviderValidationProbe>(initialMode) { ImplementationType = typeof(FirstValidProbe) };
        var replacement = LifetimeAttribute.GetLifetime(typeof(ReplacementProbe));
        var fallback = new TransientAttribute<IProviderValidationProbe> { ImplementationType = typeof(InvalidProbe) };
        var keyed = LifetimeAttribute.GetLifetime(typeof(KeyedReplacementProbe));
        var container = new DrnServiceContainer(typeof(ServiceProviderIsolationTests).Assembly,
            [original, replacement, fallback, keyed], serviceRegistrationTypes: []);
        container.AddServices(services);

        context.MethodContext.ReplaceSubstitutedInterfaces(services);

        services.Single(d => d.ServiceType == typeof(IProviderValidationProbe) && !d.IsKeyedService)
            .Lifetime.Should().Be(ServiceLifetime.Scoped);
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<DrnServiceContainerCollection>().ServiceTypeAndLifetimeMappings[typeof(IProviderValidationProbe)]
            .Should().BeSameAs(replacement);
        provider.GetRequiredService<IProviderValidationProbe>().Should().BeSameAs(substitute);
        provider.GetRequiredKeyedService<IProviderValidationProbe>("selected").Should().BeOfType<KeyedReplacementProbe>();
    }

    [Theory]
    [DataInlineUnit]
    public void Rebuilding_Should_Append_Each_Substitute_Once_With_The_Last_Unkeyed_Add_Lifetime(
        DrnTestContextUnit context, IProviderValidationProbe first, IProviderValidationProbe second)
    {
        var services = context.ServiceCollection;
        services.AddSingleton<DrnServiceContainerCollection>();
        var keyed = LifetimeAttribute.GetLifetime(typeof(KeyedReplacementProbe));
        var replacement = LifetimeAttribute.GetLifetime(typeof(ReplacementProbe));
        var additional = new TransientAttribute<IProviderValidationProbe>(RegistrationMode.Add) { ImplementationType = typeof(FirstValidProbe) };
        var container = new DrnServiceContainer(typeof(ServiceProviderIsolationTests).Assembly,
            [keyed, replacement, additional], serviceRegistrationTypes: []);
        container.AddServices(services);

        for (var build = 0; build < 2; build++)
        {
            var provider = context.BuildServiceProvider();
            services.Last(d => d.ServiceType == typeof(IProviderValidationProbe) && !d.IsKeyedService)
                .Lifetime.Should().Be(ServiceLifetime.Transient);
            var implementations = provider.GetServices<IProviderValidationProbe>().ToArray();
            implementations.Should().HaveCount(4);
            implementations[0].Should().BeOfType<ReplacementProbe>();
            implementations[1].Should().BeOfType<FirstValidProbe>();
            implementations[2].Should().BeSameAs(first);
            implementations[3].Should().BeSameAs(second);
            provider.GetRequiredKeyedService<IProviderValidationProbe>("selected").Should().BeOfType<KeyedReplacementProbe>();
        }
    }

    [Theory]
    [DataInlineUnit(ServiceLifetime.Singleton)]
    [DataInlineUnit(ServiceLifetime.Transient)]
    public void Substitutes_Should_Follow_Manual_Unkeyed_Lifetimes_When_Only_Keyed_Attributes_Exist(
        DrnTestContextUnit context, ServiceLifetime lifetime, IProviderValidationProbe substitute)
    {
        var services = context.ServiceCollection;
        services.AddSingleton<DrnServiceContainerCollection>();
        var keyed = LifetimeAttribute.GetLifetime(typeof(KeyedReplacementProbe));
        var container = new DrnServiceContainer(typeof(ServiceProviderIsolationTests).Assembly, [keyed], serviceRegistrationTypes: []);
        container.AddServices(services);

        context.BuildServiceProvider().GetRequiredService<IProviderValidationProbe>().Should().BeSameAs(substitute);
        services.Single(d => d.ServiceType == typeof(IProviderValidationProbe) && !d.IsKeyedService)
            .Lifetime.Should().Be(ServiceLifetime.Scoped);

        services.Add(new ServiceDescriptor(typeof(IProviderValidationProbe), typeof(FirstValidProbe), lifetime));
        var provider = context.BuildServiceProvider();

        services.Last(d => d.ServiceType == typeof(IProviderValidationProbe) && !d.IsKeyedService).Lifetime.Should().Be(lifetime);
        var implementations = provider.GetServices<IProviderValidationProbe>().ToArray();
        implementations.Should().HaveCount(2);
        implementations[0].Should().BeOfType<FirstValidProbe>();
        implementations[1].Should().BeSameAs(substitute);
        provider.GetRequiredKeyedService<IProviderValidationProbe>("selected").Should().BeOfType<KeyedReplacementProbe>();
    }

    [Theory]
    [DataInlineUnit]
    public void Default_Utils_Substitutes_Should_Keep_Their_Declared_Lifetime_Across_Builds(
        DrnTestContextUnit context, IDateTimeProvider substitute)
    {
        for (var build = 0; build < 2; build++)
        {
            var provider = context.BuildServiceProvider();
            context.ServiceCollection.Single(d => d.ServiceType == typeof(IDateTimeProvider)).Lifetime.Should().Be(ServiceLifetime.Singleton);
            provider.GetRequiredService<IDateTimeProvider>().Should().BeSameAs(substitute);
        }
    }

    [Theory]
    [DataInlineUnit]
    public void A_Later_TryAdd_Should_Supersede_The_Scoped_Substitute_Fallback(
        DrnTestContextUnit context, IProviderValidationProbe substitute)
    {
        var services = context.ServiceCollection;
        context.BuildServiceProvider().GetRequiredService<IProviderValidationProbe>().Should().BeSameAs(substitute);
        services.Single(d => d.ServiceType == typeof(IProviderValidationProbe)).Lifetime.Should().Be(ServiceLifetime.Scoped);

        var registration = new SingletonAttribute<IProviderValidationProbe> { ImplementationType = typeof(FirstValidProbe) };
        var container = new DrnServiceContainer(typeof(ServiceProviderIsolationTests).Assembly, [registration], serviceRegistrationTypes: []);
        container.AddServices(services);

        context.BuildServiceProvider().GetRequiredService<IProviderValidationProbe>().Should().BeSameAs(substitute);
        services.Single(d => d.ServiceType == typeof(IProviderValidationProbe)).Lifetime.Should().Be(ServiceLifetime.Singleton);
    }

    [Theory]
    [DataInlineUnit]
    public void Substitutes_Should_Use_The_Registration_Retained_By_TryAdd(DrnTestContextUnit context, IProviderValidationProbe substitute)
    {
        var services = context.ServiceCollection;
        services.AddSingleton<DrnServiceContainerCollection>();
        services.AddTransient<IProviderValidationProbe, FirstValidProbe>();
        var fallback = new ScopedAttribute<IProviderValidationProbe> { ImplementationType = typeof(InvalidProbe) };
        var container = new DrnServiceContainer(typeof(ServiceProviderIsolationTests).Assembly, [fallback], serviceRegistrationTypes: []);
        container.AddServices(services);

        for (var build = 0; build < 2; build++)
        {
            var provider = context.BuildServiceProvider();
            services.Single(d => d.ServiceType == typeof(IProviderValidationProbe)).Lifetime.Should().Be(ServiceLifetime.Transient);
            provider.GetRequiredService<IProviderValidationProbe>().Should().BeSameAs(substitute);
        }
    }

    private static ServiceCollection CreateServices()
    {
        var services = new ServiceCollection();
        var appSettings = Substitute.For<IAppSettings>();
        appSettings.Features.Returns(new DrnAppFeatures());
        appSettings.DevelopmentSettings.Returns(new DrnDevelopmentSettings());
        services.AddSingleton(appSettings);
        return services;
    }

    private static ServiceProvider CreateProvider(params Type[] implementationTypes)
    {
        var services = CreateServices();
        foreach (var implementationType in implementationTypes)
            services.AddTransient(typeof(IProviderValidationProbe), implementationType);

        var lifetimeAttribute = new TransientAttribute<IProviderValidationProbe>(RegistrationMode.Add)
        {
            ImplementationType = implementationTypes[0]
        };
        services.AddSingleton(new DrnServiceContainer(
            typeof(ServiceProviderIsolationTests).Assembly,
            [lifetimeAttribute]));

        return services.BuildServiceProvider();
    }

    public interface IProviderValidationProbe;

    public interface IMissingProbeDependency;

    public sealed class FirstValidProbe : IProviderValidationProbe;

    public sealed class SecondValidProbe : IProviderValidationProbe;

    private sealed class AsyncDisposableProbe(Task release) : IProviderValidationProbe, IAsyncDisposable
    {
        public int DisposeCount { get; private set; }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return new ValueTask(release);
        }
    }

    [Scoped<IProviderValidationProbe>(RegistrationMode.Replace)]
    public sealed class ReplacementProbe : IProviderValidationProbe;

    [SingletonWithKey<IProviderValidationProbe>("selected", RegistrationMode.Replace)]
    public sealed class KeyedReplacementProbe : IProviderValidationProbe;

    public sealed class InvalidProbe(IMissingProbeDependency dependency) : IProviderValidationProbe
    {
        public IMissingProbeDependency Dependency { get; } = dependency;
    }
}
