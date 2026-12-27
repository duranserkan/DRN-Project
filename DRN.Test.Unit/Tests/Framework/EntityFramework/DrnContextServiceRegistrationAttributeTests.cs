using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.EntityFramework.Context;
using DRN.Framework.EntityFramework.Context.Interceptors;
using DRN.Framework.EntityFramework.Extensions;
using DRN.Framework.SharedKernel.Domain;
using DRN.Framework.Testing.Contexts.Postgres;
using DRN.Framework.Utils.Entity;
using DRN.Framework.Utils.Models;
using DRN.Nexus.Infra.Databases.NexusIdentity;
using DRN.Test.Utils.Testing;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;
using Sample.Infra.Databases.DrnDataProtection;
using Sample.Infra.Databases.QA;
using Sample.Infra.Databases.QB;
using Sample.Infra.Databases.SampleIdentity;

namespace DRN.Test.Unit.Tests.Framework.EntityFramework;

[SuppressMessage("ReSharper", "AccessToDisposedClosure")]
public class DrnContextServiceRegistrationAttributeTests
{
    [Theory]
    [DataInlineUnit]
    public void Context_Registration_Should_Preserve_Startup_Discovery_Across_Assemblies(DrnTestContextUnit context)
    {
        Type[] expected = [typeof(QAContext), typeof(QBContext), typeof(DrnDataProtectionContext),
            typeof(SampleIdentityContext), typeof(NexusIdentityContext)];
        var services = context.ServiceCollection;
        services.Configure<IdentityOptions>(options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        foreach (var group in expected.GroupBy(type => type.Assembly))
        {
            var container = services.AddServicesWithAttributes(group.Key);
            services.AddServicesWithAttributes(group.Key).Should().BeSameAs(container);
            var module = container.AttributeSpecifiedModules.Should()
                .ContainSingle(m => m.ModuleAttribute is DrnContextServiceRegistrationAttribute).Which;
            module.ServiceDescriptors.Where(d => d.ServiceType.IsAssignableTo(typeof(DbContext)))
                .Select(d => d.ServiceType).Should().BeEquivalentTo(group);

            foreach (var type in group)
            {
                context.AddToConfiguration("ConnectionStrings", type.Name, $"Host=localhost;Database={type.Name}");
                services.Should().ContainSingle(d => d.ServiceType == type).Which.Lifetime.Should().Be(ServiceLifetime.Scoped);
                services.Should().ContainSingle(d => d.ServiceType == typeof(NpgsqlDataSource) && Equals(d.ServiceKey, type.Name))
                    .Which.Lifetime.Should().Be(ServiceLifetime.Singleton);
            }
        }

        foreach (var service in new[] { typeof(IDrnMaterializationInterceptor), typeof(IDrnSaveChangesInterceptor), typeof(IPaginationUtils) })
            services.Should().ContainSingle(d => d.ServiceType == service).Which.Lifetime.Should().Be(ServiceLifetime.Singleton);

        using var scope = context.CreateScope();
        var registered = DrnContextServiceRegistrationHelper.GetRegisteredDbContexts(scope.ServiceProvider);
        registered.Select(db => db.GetType()).Should().BeEquivalentTo(expected);
        PostgresContext.GetDbContextCollection(services).GetDbContexts(scope.ServiceProvider)
            .Should().Equal(registered);
        foreach (var db in registered)
        {
            var name = db.GetType().Name;
            var source = scope.ServiceProvider.GetRequiredKeyedService<NpgsqlDataSource>(name);
            new NpgsqlConnectionStringBuilder(source.ConnectionString).Database.Should().Be(name);
            db.Database.GetDbConnection().ConnectionString.Should().Be(source.ConnectionString);
        }
    }

    [Fact]
    public void Context_Registration_Should_Not_Run_When_Assembly_Contains_Only_Unattributed_Contexts()
    {
        var assembly = Substitute.For<Assembly>();
        assembly.GetTypes().Returns([typeof(UnattributedContext)]);
        var services = new ServiceCollection();

        var container = services.AddServicesWithAttributes(assembly);

        container.AttributeSpecifiedModules.Should().BeEmpty();
        services.Should().NotContain(d => d.ServiceType == typeof(UnattributedContext));
        services.Should().NotContain(d => d.ServiceType == typeof(NpgsqlDataSource) && Equals(d.ServiceKey, nameof(UnattributedContext)));
    }

    [Fact]
    public void Context_Registration_Should_Include_Unattributed_Contexts_In_Assembly_Order()
    {
        typeof(UnattributedContext).GetCustomAttributes<ServiceRegistrationAttribute>(inherit: true).Should().BeEmpty();
        Type[] types = [typeof(QBContext), typeof(TestContextWithDefaults), typeof(UnattributedContext),
            typeof(QAContext), typeof(DrnDataProtectionContext)];
        var expected = new ServiceCollection();
        expected.AddDbContextWithConventions<QBContext>();
        expected.AddDbContextWithConventions<UnattributedContext>();
        expected.AddDbContextWithConventions<QAContext>();
        expected.AddDbContextWithConventions<DrnDataProtectionContext>();
        expected.AddSingleton<IDrnMaterializationInterceptor, DrnMaterializationInterceptor>();
        expected.AddSingleton<IDrnSaveChangesInterceptor, DrnSaveChangesInterceptor>();
        expected.AddSingleton<IPaginationUtils, PaginationUtils>();

        var assembly = Substitute.For<Assembly>();
        assembly.GetTypes().Returns(types);
        var services = new ServiceCollection();
        var container = services.AddServicesWithAttributes(assembly);
        services.AddServicesWithAttributes(assembly).Should().BeSameAs(container);
        var standalone = new ServiceCollection();
        standalone.AddDbContextsWithConventions(assembly);

        var descriptors = container.AttributeSpecifiedModules.Should().ContainSingle().Which.ServiceDescriptors;
        descriptors.Select(d => d.ServiceType).Should().Equal(expected.Select(d => d.ServiceType));
        descriptors.Select(d => d.ServiceKey).Should().Equal(expected.Select(d => d.ServiceKey));
        descriptors.Select(d => d.Lifetime).Should().Equal(expected.Select(d => d.Lifetime));
        AssertRegistrationOrder(descriptors);
        AssertRegistrationOrder(services);
        AssertRegistrationOrder(standalone);

        static void AssertRegistrationOrder(IEnumerable<ServiceDescriptor> registrations)
        {
            registrations.Where(d => d.ServiceType.IsAssignableTo(typeof(DbContext))).Select(d => d.ServiceType)
                .Should().Equal(typeof(QBContext), typeof(UnattributedContext), typeof(QAContext), typeof(DrnDataProtectionContext));
            registrations.Where(d => d.ServiceType == typeof(NpgsqlDataSource)).Select(d => d.ServiceKey)
                .Should().Equal(nameof(QBContext), nameof(UnattributedContext), nameof(QAContext), nameof(DrnDataProtectionContext));
        }
    }

    [Fact]
    public void Standalone_Registration_Should_Refresh_Dynamic_Assemblies()
    {
        var dynamicAssembly = Substitute.For<Assembly>();
        dynamicAssembly.IsDynamic.Returns(true);
        dynamicAssembly.GetTypes().Returns([typeof(QAContext)]);
        var initial = new ServiceCollection();
        initial.AddServicesWithAttributes(dynamicAssembly);
        initial.Where(d => d.ServiceType.IsAssignableTo(typeof(DbContext))).Select(d => d.ServiceType)
            .Should().Equal(typeof(QAContext));

        dynamicAssembly.GetTypes().Returns([typeof(QAContext), typeof(QBContext)]);
        var services = new ServiceCollection();
        services.AddDbContextsWithConventions(dynamicAssembly);
        services.Where(d => d.ServiceType.IsAssignableTo(typeof(DbContext))).Select(d => d.ServiceType)
            .Should().Equal(typeof(QAContext), typeof(QBContext));
    }

    [Fact]
    public void GetEntityTypeValidationResult_Should_Detect_Multiple_AppIds()
    {
        Type[] domainTypes = [typeof(FirstPartitionEntity), typeof(SecondPartitionEntity)];

        var result = DrnContextServiceRegistrationAttribute.GetEntityTypeValidationResult(domainTypes);

        result.MissingEntityTypes.Should().BeEmpty();
        result.DuplicateEntityTypes.Should().BeEmpty();
        result.MultipleAppIds.Should().BeEquivalentTo([121, 122]);
    }

    [Fact]
    public void GetEntityTypeValidationResult_Should_Detect_Duplicate_EntityType_Within_Same_AppId()
    {
        Type[] domainTypes = [typeof(FirstPartitionEntity), typeof(FirstPartitionDuplicateEntity)];

        var result = DrnContextServiceRegistrationAttribute.GetEntityTypeValidationResult(domainTypes);

        result.MissingEntityTypes.Should().BeEmpty();
        result.DuplicateEntityTypes.Should().HaveCount(2);
        result.DuplicateEntityTypes.Should().AllSatisfy(d =>
        {
            d.AppId.Should().Be(121);
            d.EntityType.Should().Be(250);
            d.ToString().Should().StartWith("AppId 121, EntityType 250:");
        });
        result.MultipleAppIds.Should().BeEmpty();

        Action register = () => EntityTypeRegistry.Register(domainTypes);
        var failure = register.Should().ThrowExactly<ConfigurationException>().Which;
        failure.Status.Should().Be(500);
        failure.Message.Should().Contain(nameof(FirstPartitionEntity)).And.Contain(nameof(FirstPartitionDuplicateEntity));
    }

    [Fact]
    public void GetEntityTypeValidationResult_Should_Allow_TestApp_With_Production_App()
    {
        Type[] domainTypes = [typeof(FirstPartitionEntity), typeof(TestPartitionEntity)];

        var result = DrnContextServiceRegistrationAttribute.GetEntityTypeValidationResult(domainTypes);

        result.MissingEntityTypes.Should().BeEmpty();
        result.DuplicateEntityTypes.Should().BeEmpty();
        result.MultipleAppIds.Should().BeEmpty();
        result.NonTestAppIds.Should().BeEquivalentTo([121]);
    }

    [Theory]
    [DataInlineUnit((byte)55)]
    [DataInlineUnit((byte)0)]
    public void ValidateEntityTypes_With_Mismatched_Configured_AppId_Should_Throw_ConfigurationException(byte appId)
    {
        var options = new DbContextOptionsBuilder<TestValidationDbContext>()
            .UseNpgsql("Host=localhost;Database=test")
            .Options;
        using var dbContext = new TestValidationDbContext(options);

        var appSettings = Substitute.For<IAppSettings>();
        appSettings.NexusAppSettings.Returns(new NexusAppSettings { AppId = appId });

        var act = () => DrnContextServiceRegistrationAttribute.ValidateEntityTypes(dbContext, scopedLog: null, appSettings);

        act.Should().ThrowExactly<ConfigurationException>()
            .WithMessage($"*NexusAppSettings:AppId ({appId}) does not match TestValidationDbContext domain partition AppId (121)*");
    }

    [Fact]
    public void ValidateEntityTypes_With_Matching_Configured_AppId_Should_Succeed()
    {
        var options = new DbContextOptionsBuilder<TestValidationDbContext>()
            .UseNpgsql("Host=localhost;Database=test")
            .Options;
        using var dbContext = new TestValidationDbContext(options);

        var matchingAppSettings = Substitute.For<IAppSettings>();
        matchingAppSettings.NexusAppSettings.Returns(new NexusAppSettings { AppId = 121 });

        var actMatching = () => DrnContextServiceRegistrationAttribute.ValidateEntityTypes(dbContext, scopedLog: null, matchingAppSettings);

        actMatching.Should().NotThrow();
    }

    [Fact]
    public void ValidateEntityTypes_With_Zero_Configured_AppId_And_DefaultApp_Domain_Should_Succeed()
    {
        var options = new DbContextOptionsBuilder<TestDefaultValidationDbContext>()
            .UseNpgsql("Host=localhost;Database=test")
            .Options;
        using var dbContext = new TestDefaultValidationDbContext(options);

        var zeroAppSettings = Substitute.For<IAppSettings>();
        zeroAppSettings.NexusAppSettings.Returns(new NexusAppSettings { AppId = 0 });

        var act = () => DrnContextServiceRegistrationAttribute.ValidateEntityTypes(dbContext, scopedLog: null, zeroAppSettings);

        act.Should().NotThrow();
    }

    [Fact]
    public void ValidateEntityTypes_With_MultiApp_Host_Should_Allow_Secondary_Partition_When_Primary_AppId_Is_Registered()
    {
        var options = new DbContextOptionsBuilder<TestSecondaryValidationDbContext>()
            .UseNpgsql("Host=localhost;Database=test")
            .Options;
        using var dbContext = new TestSecondaryValidationDbContext(options);

        // AppSettings is configured with primary partition (121)
        var primaryAppSettings = Substitute.For<IAppSettings>();
        primaryAppSettings.NexusAppSettings.Returns(new NexusAppSettings { AppId = 121 });

        var primaryOptions = new DbContextOptionsBuilder<TestValidationDbContext>()
            .UseNpgsql("Host=localhost;Database=test")
            .Options;
        using var primaryDbContext = new TestValidationDbContext(primaryOptions);

        var serviceProvider = Substitute.For<IServiceProvider>();
        var descriptor = new ServiceDescriptor(typeof(TestValidationDbContext), primaryDbContext);
        var module = new AttributeSpecifiedServiceModule([descriptor], new DrnContextServiceRegistrationAttribute());
        var container = new DrnServiceContainer(typeof(TestValidationDbContext).Assembly, [], [module]);
        serviceProvider.GetService(typeof(IEnumerable<DrnServiceContainer>)).Returns(new[] { container });
        serviceProvider.GetService(typeof(TestValidationDbContext)).Returns(primaryDbContext);

        // Secondary partition (122) in DbContext should succeed because primary partition (121) is registered in host containers
        var act = () => DrnContextServiceRegistrationAttribute.ValidateEntityTypes(dbContext, scopedLog: null, primaryAppSettings, serviceProvider);

        act.Should().NotThrow();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public void Open_Generic_Collection_Should_Respect_Host_Context_And_Assembly_Selection(bool explicitEmpty)
    {
        using var settings = SettingsProvider.Development<FirstValidationApp>();
        using var primary = new TestValidationDbContext(new DbContextOptionsBuilder<TestValidationDbContext>()
            .UseNpgsql(npgsqlOptionsAction: null).Options);
        using var secondary = new TestSecondaryValidationDbContext(new DbContextOptionsBuilder<TestSecondaryValidationDbContext>()
            .UseNpgsql(npgsqlOptionsAction: null).Options);
        var services = CreateValidationServices(settings, ServiceDescriptor.Singleton(primary), ServiceDescriptor.Singleton(secondary));
        var hostEntity = typeof(DRN.MultiApp.Testing.CoLocatedNonModelDomainEntity);
        services.AddSingleton(new DrnServiceContainer(hostEntity.Assembly, [], serviceRegistrationTypes: []));
        if (explicitEmpty)
            services.AddSingleton<IEnumerable<DrnServiceContainer>>([]);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var scoped = scope.ServiceProvider;
        scoped.GetServices<DrnServiceContainer>().Should().BeEmpty();
        var registered = DrnContextServiceRegistrationHelper.GetRegisteredDbContexts(scoped);
        var hostTypes = DrnContextServiceRegistrationAttribute.GetHostDomainEntityTypes(scoped, registered);
        var validate = () => DrnContextServiceRegistrationAttribute.ValidateEntityTypes(secondary, null, settings, scoped);

        if (explicitEmpty)
        {
            registered.Should().BeEmpty();
            hostTypes.Should().NotContain(hostEntity);
            validate.Should().ThrowExactly<ConfigurationException>().WithMessage("*NexusAppSettings:AppId*");
            return;
        }

        registered.Should().Equal(primary, secondary);
        hostTypes.Should().Contain(hostEntity);
        validate.Should().NotThrow();
    }

    [Fact]
    public async Task Startup_Should_Reject_A_Hidden_Invalid_Context_Before_Reading_The_First_Database()
    {
        using var settings = SettingsProvider.Development<FirstValidationApp>();
        // Neither context has a connection. Reading migration history before validating both models would fail.
        await using var first = new TestValidationDbContext(new DbContextOptionsBuilder<TestValidationDbContext>()
            .UseNpgsql(npgsqlOptionsAction: null).Options);
        await using var invalid = new TestMultiAppValidationDbContext(new DbContextOptionsBuilder<TestMultiAppValidationDbContext>()
            .UseNpgsql(npgsqlOptionsAction: null).Options);
        var services = CreateValidationServices(settings, ServiceDescriptor.Singleton(first), ServiceDescriptor.Singleton(invalid));
        await using var provider = services.BuildServiceProvider();

        Func<Task> validate = () => provider.ValidateServicesAddedByAttributesAsync();

        await validate.Should().ThrowExactlyAsync<ConfigurationException>().WithMessage("*multipleAppIds*");
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Startup_Should_Require_Every_Hidden_Context_Before_Reading_The_First_Database(bool removeRegistration)
    {
        using var settings = SettingsProvider.Development<FirstValidationApp>();
        await using var first = new TestValidationDbContext(new DbContextOptionsBuilder<TestValidationDbContext>()
            .UseNpgsql(npgsqlOptionsAction: null).Options);
        var second = ServiceDescriptor.Scoped<TestSecondaryValidationDbContext>(_ => null!);
        var services = CreateValidationServices(settings, ServiceDescriptor.Singleton(first), second);
        if (removeRegistration)
            services.Remove(second).Should().BeTrue();

        await using var provider = services.BuildServiceProvider();

        Func<Task> validate = () => provider.ValidateServicesAddedByAttributesAsync();

        await validate.Should().ThrowExactlyAsync<InvalidOperationException>()
            .WithMessage($"*{nameof(TestSecondaryValidationDbContext)}*");
    }

    [Theory]
    [DataInlineUnit]
    public async Task Startup_Should_Reject_A_Context_When_An_Open_Generic_Collection_Hides_EF_Options(DrnTestContextUnit context)
    {
        var assembly = Substitute.For<Assembly>();
        assembly.GetTypes().Returns([typeof(QAContext)]);
        context.AddToConfiguration("ConnectionStrings", nameof(QAContext), "Host=localhost;Database=QAContext");
        context.ServiceCollection.AddServicesWithAttributes(assembly);
        context.ServiceCollection.AddTransient(typeof(IEnumerable<>), typeof(Collection<>));

        using var scope = context.CreateScope();
        var scoped = scope.ServiceProvider;
        scoped.GetRequiredService<IDbContextOptionsConfiguration<QAContext>>().Should().NotBeNull();
        scoped.GetServices<IDbContextOptionsConfiguration<QAContext>>().Should().BeEmpty();
        var registered = DrnContextServiceRegistrationHelper.GetRegisteredDbContexts(scoped);
        registered.Should().ContainSingle().Which.Should().BeOfType<QAContext>();

        Func<Task> validate = () => context.ValidateServicesAsync(ignore: _ => true);

        await validate.Should().ThrowExactlyAsync<InvalidOperationException>().WithMessage(CoreStrings.NoProviderConfigured);
    }

    private static IServiceCollection CreateValidationServices(IAppSettings settings, params ServiceDescriptor[] descriptors)
    {
        IServiceCollection services = new ServiceCollection();
        services.AddSingleton(settings);
        services.Add(descriptors);

        var module = new AttributeSpecifiedServiceModule(descriptors, new DrnContextServiceRegistrationAttribute());
        services.AddSingleton(new DrnServiceContainer(typeof(TestValidationDbContext).Assembly, [], serviceRegistrationTypes: [],
            attributeSpecifiedModules: [module]));
        services.AddTransient(typeof(IEnumerable<>), typeof(Collection<>));
        return services;
    }

    [Fact]
    public void ValidateEntityTypes_With_MultiApp_Host_Should_Allow_Secondary_Partition_When_Primary_AppId_Is_Zero()
    {
        var options = new DbContextOptionsBuilder<TestSecondaryValidationDbContext>()
            .UseNpgsql("Host=localhost;Database=test")
            .Options;
        using var dbContext = new TestSecondaryValidationDbContext(options);

        // AppSettings is configured with primary partition (0 - DefaultApp)
        var zeroAppSettings = Substitute.For<IAppSettings>();
        zeroAppSettings.NexusAppSettings.Returns(new NexusAppSettings { AppId = 0 });

        var defaultOptions = new DbContextOptionsBuilder<TestDefaultValidationDbContext>()
            .UseNpgsql("Host=localhost;Database=test")
            .Options;
        using var defaultDbContext = new TestDefaultValidationDbContext(defaultOptions);

        var serviceProvider = Substitute.For<IServiceProvider>();
        var descriptor = new ServiceDescriptor(typeof(TestDefaultValidationDbContext), defaultDbContext);
        var module = new AttributeSpecifiedServiceModule([descriptor], new DrnContextServiceRegistrationAttribute());
        var container = new DrnServiceContainer(typeof(TestDefaultValidationDbContext).Assembly, [], [module]);
        serviceProvider.GetService(typeof(IEnumerable<DrnServiceContainer>)).Returns(new[] { container });
        serviceProvider.GetService(typeof(TestDefaultValidationDbContext)).Returns(defaultDbContext);

        // Secondary partition (122) in DbContext should succeed because primary partition (0) is registered in host containers
        var act = () => DrnContextServiceRegistrationAttribute.ValidateEntityTypes(dbContext, scopedLog: null, zeroAppSettings, serviceProvider);

        act.Should().NotThrow();
    }

    [Fact]
    public void ValidateEntityTypes_With_Multiple_Production_AppIds_In_Same_DbContext_Should_Throw_ConfigurationException()
    {
        var options = new DbContextOptionsBuilder<TestMultiAppValidationDbContext>()
            .UseNpgsql("Host=localhost;Database=test")
            .Options;
        using var dbContext = new TestMultiAppValidationDbContext(options);

        var matchingAppSettings = Substitute.For<IAppSettings>();
        matchingAppSettings.NexusAppSettings.Returns(new NexusAppSettings { AppId = 121 });

        var actNullLog = () => DrnContextServiceRegistrationAttribute.ValidateEntityTypes(dbContext, scopedLog: null, matchingAppSettings);
        actNullLog.Should().ThrowExactly<ConfigurationException>()
            .WithMessage("*multipleAppIds*");

        var scopedLog = Substitute.For<IScopedLog>();
        var actWithLog = () => DrnContextServiceRegistrationAttribute.ValidateEntityTypes(dbContext, scopedLog, matchingAppSettings);
        actWithLog.Should().ThrowExactly<ConfigurationException>()
            .WithMessage("*MultipleAppIds (121, 122)*");
    }

    [Fact]
    public void GetAllDomainEntityTypes_Should_Return_Only_Model_Entities()
    {
        var options = new DbContextOptionsBuilder<TestValidationDbContext>()
            .UseNpgsql("Host=localhost;Database=test")
            .Options;
        using var dbContext = new TestValidationDbContext(options);

        var domainTypes = DrnContextServiceRegistrationAttribute.GetAllDomainEntityTypes(dbContext);

        domainTypes.Should().Contain(typeof(FirstPartitionEntity));
        domainTypes.Should().NotContain(typeof(SecondPartitionEntity));
    }

    [Fact]
    public void GetModelDomainEntityTypes_Should_Include_Only_Model_Entities()
    {
        var options = new DbContextOptionsBuilder<TestValidationDbContext>()
            .UseNpgsql("Host=localhost;Database=test")
            .Options;
        using var dbContext = new TestValidationDbContext(options);

        var modelTypes = DrnContextServiceRegistrationAttribute.GetModelDomainEntityTypes(dbContext);
        modelTypes.Should().Contain(typeof(FirstPartitionEntity));
        modelTypes.Should().NotContain(typeof(SecondPartitionEntity));
    }

    [Fact]
    public void ValidateEntityTypes_With_CoLocated_SinglePartition_Contexts_In_NonTest_Assembly_Should_Succeed()
    {
        var firstOptions = new DbContextOptionsBuilder<DRN.MultiApp.Testing.CoLocatedFirstContext>()
            .UseNpgsql("Host=localhost;Database=test")
            .Options;
        using var firstDbContext = new DRN.MultiApp.Testing.CoLocatedFirstContext(firstOptions);

        var secondOptions = new DbContextOptionsBuilder<DRN.MultiApp.Testing.CoLocatedSecondContext>()
            .UseNpgsql("Host=localhost;Database=test")
            .Options;
        using var secondDbContext = new DRN.MultiApp.Testing.CoLocatedSecondContext(secondOptions);

        // Both contexts are co-located in DRN.MultiApp.Testing (non-test assembly)
        typeof(DRN.MultiApp.Testing.CoLocatedFirstContext).Assembly.FullName
            .Should().Be(typeof(DRN.MultiApp.Testing.CoLocatedSecondContext).Assembly.FullName);

        var firstAppSettings = Substitute.For<IAppSettings>();
        firstAppSettings.NexusAppSettings.Returns(new NexusAppSettings { AppId = MultiApp.Testing.CoLocatedFirstApp.AppId });

        var secondAppSettings = Substitute.For<IAppSettings>();
        secondAppSettings.NexusAppSettings.Returns(new NexusAppSettings { AppId = MultiApp.Testing.CoLocatedSecondApp.AppId });

        var actFirst = () => DrnContextServiceRegistrationAttribute.ValidateEntityTypes(firstDbContext, scopedLog: null, firstAppSettings);
        var actSecond = () => DrnContextServiceRegistrationAttribute.ValidateEntityTypes(secondDbContext, scopedLog: null, secondAppSettings);

        actFirst.Should().NotThrow();
        actSecond.Should().NotThrow();
    }

    [Fact]
    public void GetHostDomainEntityTypes_Should_Discover_Entities_From_Explicitly_Registered_Host_Assembly()
    {
        var serviceProvider = Substitute.For<IServiceProvider>();
        var testingContainer = new DrnServiceContainer(typeof(DRN.MultiApp.Testing.CoLocatedNonModelDomainEntity).Assembly, []);
        serviceProvider.GetService(typeof(IEnumerable<DrnServiceContainer>)).Returns(new[] { testingContainer });

        var hostEntities = DrnContextServiceRegistrationAttribute.GetHostDomainEntityTypes(serviceProvider, []);

        hostEntities.Should().Contain(typeof(DRN.MultiApp.Testing.CoLocatedFirstEntity));
        hostEntities.Should().Contain(typeof(DRN.MultiApp.Testing.CoLocatedSecondEntity));
        hostEntities.Should().Contain(typeof(DRN.MultiApp.Testing.CoLocatedNonModelDomainEntity));
        hostEntities.Should().NotContain(MultiApp.Testing.CoLocatedPrivateEntityFixture.EntityType);

        EntityTypeRegistry.Register(hostEntities);
        var entityTypeId = new EntityTypeId(2, MultiApp.Testing.CoLocatedFirstApp.AppId);
        EntityTypeRegistry.GetEntityType(entityTypeId).Should().Be<DRN.MultiApp.Testing.CoLocatedNonModelDomainEntity>();
    }

    [Fact]
    public void GetAssemblyDomainEntityTypes_When_ReflectionTypeLoadException_Thrown_Should_Wrap_With_Loader_Diagnostics()
    {
        var assembly = Substitute.For<Assembly>();
        var loaderException = new TypeLoadException("Could not load type 'BrokenType'.");
        var reflectionException = new ReflectionTypeLoadException([null], [loaderException]);
        assembly.GetTypes().Returns(_ => throw reflectionException);
        assembly.GetName().Returns(new AssemblyName("BrokenTestAssembly"));

        var act = () => DrnContextServiceRegistrationAttribute.GetAssemblyDomainEntityTypes(assembly);

        act.Should().ThrowExactly<ConfigurationException>()
            .WithMessage("*Failed to load types from assembly 'BrokenTestAssembly' for domain entity validation*")
            .WithMessage("*Could not load type 'BrokenType'*")
            .WithInnerExceptionExactly<ReflectionTypeLoadException>();
    }

    [Fact]
    public void GetAssemblyDomainEntityTypes_When_ReflectionTypeLoadException_With_Empty_LoaderExceptions_Should_Include_Exception_Message()
    {
        var assembly = Substitute.For<Assembly>();
        var reflectionException = new ReflectionTypeLoadException([], []);
        assembly.GetTypes().Returns(_ => throw reflectionException);
        assembly.GetName().Returns(new AssemblyName("BrokenTestAssemblyWithoutLoaders"));

        var act = () => DrnContextServiceRegistrationAttribute.GetAssemblyDomainEntityTypes(assembly);

        var exception = act.Should().ThrowExactly<ConfigurationException>().Which;
        exception.Message.Should().Contain("Failed to load types from assembly 'BrokenTestAssemblyWithoutLoaders' for domain entity validation");
        exception.Message.Should().Contain(reflectionException.Message);
        exception.InnerException.Should().BeOfType<ReflectionTypeLoadException>();
    }

    [Fact]
    public void GetHostDomainEntityTypes_When_Host_Container_Assembly_Throws_ReflectionTypeLoadException_Should_Propagate_Loader_Diagnostics()
    {
        var assembly = Substitute.For<Assembly>();
        var loaderException = new TypeLoadException("Could not load type 'HostBrokenType'.");
        var reflectionException = new ReflectionTypeLoadException([null], [loaderException]);
        assembly.GetTypes().Returns(_ => throw reflectionException);
        assembly.GetName().Returns(new AssemblyName("BrokenHostAssembly"));

        var serviceProvider = Substitute.For<IServiceProvider>();
        var container = new DrnServiceContainer(assembly, lifetimeAttributes: [], serviceRegistrationTypes: []);
        serviceProvider.GetService(typeof(IEnumerable<DrnServiceContainer>)).Returns(new[] { container });

        var act = () => DrnContextServiceRegistrationAttribute.GetHostDomainEntityTypes(serviceProvider, []);

        act.Should().ThrowExactly<ConfigurationException>()
            .WithMessage("*Failed to load types from assembly 'BrokenHostAssembly' for domain entity validation*")
            .WithMessage("*Could not load type 'HostBrokenType'*")
            .WithInnerExceptionExactly<ReflectionTypeLoadException>();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task ProcessChangeModelAsync_With_Pending_Model_Changes_Should_Throw_Regardless_Of_Migrate_Flag(bool migrate)
    {
        var options = new DbContextOptionsBuilder<TestValidationDbContext>()
            .UseNpgsql("Host=localhost;Database=test")
            .Options;
        await using var dbContext = new TestValidationDbContext(options);

        var serviceProvider = Substitute.For<IServiceProvider>();
        var appSettings = Substitute.For<IAppSettings>();

        var flags = new DbContextChangeModelFlags(
            HasPendingModelChanges: true,
            NpgsqlDbContextOptionsPrototypeFlag: false,
            UsePrototypeModeWhenMigrationExists: false)
        {
            Migrate = migrate,
            DevelopmentSettingsPrototypeFlag = false
        };

        var changeModel = new DbContextChangeModel(
            name: "TestContext",
            migrations: ["Migration1"],
            appliedMigrations: ["Migration1"],
            flags: flags);

        var act = () => DrnContextServiceRegistrationHelper.ProcessChangeModelAsync(
            dbContext, serviceProvider, appSettings, changeModel, scopedLog: null);

        await act.Should().ThrowExactlyAsync<ConfigurationException>()
            .WithMessage("*TestContext has pending model changes. Create migration or enable Prototype Mode in DrnDevelopmentSettings.*");
    }

    [Fact]
    public void VerifyPendingModelChanges_Without_Pending_Model_Changes_Should_Not_Throw()
    {
        var flags = new DbContextChangeModelFlags(
            HasPendingModelChanges: false,
            NpgsqlDbContextOptionsPrototypeFlag: false,
            UsePrototypeModeWhenMigrationExists: false);

        var changeModel = new DbContextChangeModel(
            name: "TestContext",
            migrations: ["Migration1"],
            appliedMigrations: ["Migration1"],
            flags: flags);

        var act = () => DrnContextServiceRegistrationHelper.VerifyPendingModelChanges(changeModel);

        act.Should().NotThrow();
    }

    [Fact]
    public void VerifyPendingModelChanges_When_Prototype_Blocked_By_Applied_Migrations_Should_Throw_ConfigurationException()
    {
        var flags = new DbContextChangeModelFlags(
            HasPendingModelChanges: true,
            NpgsqlDbContextOptionsPrototypeFlag: true,
            UsePrototypeModeWhenMigrationExists: false)
        {
            Migrate = true,
            DevelopmentSettingsPrototypeFlag = true
        };

        var changeModel = new DbContextChangeModel(
            name: "TestContext",
            migrations: ["Migration1"],
            appliedMigrations: ["Migration1"],
            flags: flags);

        var act = () => DrnContextServiceRegistrationHelper.VerifyPendingModelChanges(changeModel);

        act.Should().ThrowExactly<ConfigurationException>()
            .WithMessage("*TestContext has pending model changes, but prototype recreation is blocked because migrations are applied to the database. Create migration or enable UsePrototypeModeWhenMigrationExists.*");
    }

    [Theory]
    [DataInlineUnit("Production", false)]
    [DataInlineUnit("Development", true)]
    public void LogChanges_Should_Log_Auto_Migration_Status(string environment, bool migrate)
    {
        var scopedLog = Substitute.For<IScopedLog>();
        var flags = new DbContextChangeModelFlags(
            HasPendingModelChanges: false,
            NpgsqlDbContextOptionsPrototypeFlag: false,
            UsePrototypeModeWhenMigrationExists: false)
        {
            Migrate = migrate
        };

        var changeModel = new DbContextChangeModel(
            name: "TestContext",
            migrations: ["Migration1"],
            appliedMigrations: ["Migration1"],
            flags: flags);

        changeModel.LogChanges(scopedLog, environment);

        if (!migrate)
            scopedLog.Received(1).AddToActions($"TestContext auto migration disabled in {environment}");
        else
            scopedLog.DidNotReceive().AddToActions(Arg.Is<string>(s => s.Contains("auto migration disabled")));
    }
}

public sealed class UnattributedContext(DbContextOptions<UnattributedContext> options) : DbContext(options), IDrnContext
{
    public DbSet<TEntity> GetEntities<TEntity>() where TEntity : SourceKnownEntity => Set<TEntity>();

    public void ConfigureDesignTimeServices(IServiceCollection serviceCollection) => throw new NotSupportedException();
}

public class TestValidationDbContext(DbContextOptions<TestValidationDbContext> options) : DbContext(options)
{
    public DbSet<FirstPartitionEntity> Entities => Set<FirstPartitionEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        this.ModelCreatingDefaults(modelBuilder);
    }
}

public class TestMultiAppValidationDbContext(DbContextOptions<TestMultiAppValidationDbContext> options) : DbContext(options)
{
    public DbSet<FirstPartitionEntity> FirstEntities => Set<FirstPartitionEntity>();
    [IgnoreLog]
    public DbSet<SecondPartitionEntity> SecondEntities => Set<SecondPartitionEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        this.ModelCreatingDefaults(modelBuilder);
    }
}

public class TestSecondaryValidationDbContext(DbContextOptions<TestSecondaryValidationDbContext> options) : DbContext(options)
{
    public DbSet<SecondPartitionEntity> Entities => Set<SecondPartitionEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        this.ModelCreatingDefaults(modelBuilder);
    }
}

public class TestDefaultValidationDbContext(DbContextOptions<TestDefaultValidationDbContext> options) : DbContext(options)
{
    public DbSet<DefaultPartitionEntity> Entities => Set<DefaultPartitionEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        this.ModelCreatingDefaults(modelBuilder);
    }
}

public readonly struct FirstValidationApp : IAppId
{
    public const byte Value = 121;
    public static byte AppId => Value;
}

public readonly struct SecondValidationApp : IAppId
{
    public const byte Value = 122;
    public static byte AppId => Value;
}

[FixtureEntityType<FirstValidationApp>(FixtureEntityTypes.PartitionValidation)]
public sealed class FirstPartitionEntity : SourceKnownEntity
{
    public override Dto ToDto() => new(this);
}

[SuppressMessage("DRN.Domain", "DRNENTITY002", Justification = "Intentional duplicate entity type exercises runtime validation.")]
[FixtureEntityType<FirstValidationApp>(FixtureEntityTypes.PartitionValidation)]
public sealed class FirstPartitionDuplicateEntity : SourceKnownEntity
{
    public override Dto ToDto() => new(this);
}

[FixtureEntityType<SecondValidationApp>(FixtureEntityTypes.PartitionValidation)]
public sealed class SecondPartitionEntity : SourceKnownEntity
{
    public override Dto ToDto() => new(this);
}

[FixtureEntityType<TestApp>(FixtureEntityTypes.PartitionValidation)]
public sealed class TestPartitionEntity : SourceKnownEntity
{
    public override Dto ToDto() => new(this);
}

[FixtureEntityType<DefaultApp>(FixtureEntityTypes.PartitionValidation)]
public sealed class DefaultPartitionEntity : SourceKnownEntity
{
    public override Dto ToDto() => new(this);
}
