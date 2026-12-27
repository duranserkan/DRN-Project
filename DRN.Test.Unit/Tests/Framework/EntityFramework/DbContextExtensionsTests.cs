using System.Diagnostics.CodeAnalysis;
using DRN.Framework.EntityFramework.Attributes;
using DRN.Framework.EntityFramework.Context;
using DRN.Framework.EntityFramework.Extensions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DRN.Test.Unit.Tests.Framework.EntityFramework;

public class DbContextExtensionsTests
{
    [Theory]
    [DataInlineUnit("Acme.Data", "Acme.Data", true)]
    [DataInlineUnit("Acme.Data.Configurations", "Acme.Data", true)]
    [DataInlineUnit("Acme.Data.Configurations.Sub", "Acme.Data", true)]
    [DataInlineUnit("Acme.Database", "Acme.Data", false)]
    [DataInlineUnit("Acme.DataOther", "Acme.Data", false)]
    [DataInlineUnit("Other.Acme.Data", "Acme.Data", false)]
    [DataInlineUnit(null, "Acme.Data", false)]
    [DataInlineUnit("Acme.Data", null, false)]
    [DataInlineUnit(null, null, true)]
    public void IsExactOrChildNamespace_Should_Only_Accept_Exact_Or_True_Child_Namespaces(
        string? typeNamespace, string? contextNamespace, bool expected)
    {
        var result = DbContextExtensions.IsExactOrChildNamespace(typeNamespace, contextNamespace);
        result.Should().Be(expected);
    }

    [Fact]
    public void ConfigureNpgsqlDataSourceBuilder_Should_Invoke_Registered_Attributes_With_Null_ServiceProvider()
    {
        var builder = new NpgsqlDataSourceBuilder("Host=localhost;Database=test");
        builder.ConfigureNpgsqlDataSourceBuilder<TestContextWithCustomAttribute>();

        builder.ConnectionStringBuilder.ApplicationName.Should().Be("CustomApp");
        builder.ConnectionStringBuilder.CommandTimeout.Should().Be(42);
    }

    [Fact]
    public void DrnContextDefaults_ConfigureNpgsqlDataSource_Should_Fallback_To_ContextName_When_ServiceProvider_Is_Null()
    {
        var builder = new NpgsqlDataSourceBuilder("Host=localhost;Database=test");
        builder.ConfigureNpgsqlDataSourceBuilder<TestContextWithDefaults>();

        builder.ConnectionStringBuilder.ApplicationName.Should().Be(nameof(TestContextWithDefaults));
    }

    [Fact]
    public void CreateDbContext_With_ConnectionString_Should_Invoke_ConfigureNpgsqlDataSourceBuilder()
    {
        string[] args = ["Host=localhost;Database=test"];
        using var context = args.CreateDbContext<TestContextWithCustomAttribute>();

        context.Should().NotBeNull();

        var csBuilder = new NpgsqlConnectionStringBuilder(context.Database.GetDbConnection().ConnectionString);
        csBuilder.Host.Should().Be("localhost");
        csBuilder.Database.Should().Be("test");
        csBuilder.ApplicationName.Should().Be("CustomApp");
        csBuilder.CommandTimeout.Should().Be(42);
    }

    [Theory]
    [DataInlineUnit("Host=db1,db2;Database=qa", null, false)]
    [DataInlineUnit("Host=db1,db2;Database=qa;Target Session Attributes=read-write;Load Balance Hosts=true", "read-write", true)]
    public void AddDbContextWithConventions_Should_Isolate_SingleHost_And_MultiHost_DataSources(
        DrnTestContextUnit context, string multiHostConnectionString, string? targetSessionAttributes, bool loadBalanceHosts)
    {
        context.AddToConfiguration("ConnectionStrings", nameof(TestContextWithDefaults),
            "Host=localhost;Database=local;Application Name=LocalApp");
        context.AddToConfiguration("ConnectionStrings", nameof(TestContextWithCustomAttribute), multiHostConnectionString);
        context.ServiceCollection.AddServicesWithAttributes(typeof(DbContextConventions).Assembly);
        context.ServiceCollection.AddDbContextWithConventions<TestContextWithDefaults>();
        context.ServiceCollection.AddDbContextWithConventions<TestContextWithCustomAttribute>();

        using var scope = context.CreateScope();
        var services = scope.ServiceProvider;
        var singleSource = services.GetRequiredKeyedService<NpgsqlDataSource>(nameof(TestContextWithDefaults));
        var multiSource = services.GetRequiredKeyedService<NpgsqlDataSource>(nameof(TestContextWithCustomAttribute));
        var singleContext = services.GetRequiredService<TestContextWithDefaults>();
        var multiContext = services.GetRequiredService<TestContextWithCustomAttribute>();

        singleSource.Should().NotBeOfType<NpgsqlMultiHostDataSource>();
        singleContext.Database.GetDbConnection().ConnectionString.Should().Be(singleSource.ConnectionString);
        var single = new NpgsqlConnectionStringBuilder(singleSource.ConnectionString);
        single.Host.Should().Be("localhost");
        single.Database.Should().Be("local");
        single.ApplicationName.Should().Be("LocalApp");
        single.TargetSessionAttributes.Should().BeNull();
        single.LoadBalanceHosts.Should().BeFalse();

        multiSource.Should().BeOfType<NpgsqlMultiHostDataSource>();
        multiContext.Database.GetDbConnection().ConnectionString.Should().Be(multiSource.ConnectionString);
        var multi = new NpgsqlConnectionStringBuilder(multiSource.ConnectionString);
        multi.Host.Should().Be("db1,db2");
        multi.Database.Should().Be("qa");
        multi.TargetSessionAttributes.Should().Be(targetSessionAttributes);
        multi.LoadBalanceHosts.Should().Be(loadBalanceHosts);
        multi.ApplicationName.Should().Be("CustomApp");
        multi.CommandTimeout.Should().Be(42);
    }

    [Fact]
    public void ConfigureNpgsqlDataSourceBuilder_Should_Override_Inherited_Performance_Defaults_And_Apply_Custom_Options()
    {
        var builder = new NpgsqlDataSourceBuilder("Host=localhost;Database=test");
        builder.ConfigureNpgsqlDataSourceBuilder<DerivedOptionsContext>();

        DbContextConventions.GetContextAttributes<DerivedOptionsContext>()
            .OfType<DrnContextPerformanceDefaultsAttribute>().Should().ContainSingle();
        builder.ConnectionStringBuilder.MaxPoolSize.Should().Be(50);
        builder.ConnectionStringBuilder.ApplicationName.Should().Be("CustomApp");
        builder.ConnectionStringBuilder.CommandTimeout.Should().Be(42);
    }

    [Fact]
    [SuppressMessage("Usage", "CA2263", Justification = "Verifies both the generic and runtime Type overloads.")]
    public void GetContextAttributes_Should_Reject_Repeated_Options_Type()
    {
        var genericAct = () => DbContextConventions.GetContextAttributes<RepeatedOptionsContext>();
        var typeAct = () => DbContextConventions.GetContextAttributes(typeof(RepeatedOptionsContext));
        var inheritedAct = () => DbContextConventions.GetContextAttributes(typeof(DerivedRepeatableOptionsContext));

        genericAct.Should().Throw<ConfigurationException>().WithMessage($"*{nameof(RepeatableOptionsAttribute)}*");
        typeAct.Should().Throw<ConfigurationException>().WithMessage($"*{nameof(RepeatableOptionsAttribute)}*");
        inheritedAct.Should().Throw<ConfigurationException>().WithMessage($"*{nameof(RepeatableOptionsAttribute)}*");
    }

    [Theory]
    [DataInlineUnit(null, 19)]
    [DataInlineUnit("", 19)]
    [DataInlineUnit("   ", 19)]
    [DataInlineUnit("17", 17)]
    public void DrnContextDefaults_GetCompatibilityMajorVersion_Should_Use_Configured_Or_Default_Version(
        string? configuredMajor, int expectedMajor)
    {
        var settings = Substitute.For<IAppSettings>();
        settings.GetValue<string>(DrnContextDefaultsAttribute.CompatibilityMajorVersionKey).Returns(configuredMajor);
        using var provider = new ServiceCollection().AddSingleton(settings).BuildServiceProvider();

        DrnContextDefaultsAttribute.GetCompatibilityMajorVersion(provider, _ => "15").Should().Be(expectedMajor);
    }

    [Theory]
    [DataInlineUnit(false, null, 19)]
    [DataInlineUnit(false, "16", 16)]
    [DataInlineUnit(true, null, 19)]
    [DataInlineUnit(true, "17", 17)]
    public void DrnContextDefaults_GetCompatibilityMajorVersion_Should_Fall_Back_To_Environment_Variable_Without_AppSettings(
        bool hasProviderWithoutSettings, string? envMajor, int expectedMajor)
    {
        using var provider = hasProviderWithoutSettings ? new ServiceCollection().BuildServiceProvider() : null;
        string? requestedKey = null;

        var major = DrnContextDefaultsAttribute.GetCompatibilityMajorVersion(provider, key =>
        {
            requestedKey = key;
            return envMajor;
        });

        requestedKey.Should().Be(DrnContextDefaultsAttribute.CompatibilityMajorVersionEnvironmentVariable);
        major.Should().Be(expectedMajor);
    }

    [Theory]
    [DataInlineUnit("0")]
    [DataInlineUnit("-1")]
    [DataInlineUnit("abc")]
    [DataInlineUnit("17.5")]
    public void DrnContextDefaults_ConfigureNpgsqlOptions_Should_Reject_Invalid_CompatibilityMajorVersion(string invalidMajor)
    {
        var settings = Substitute.For<IAppSettings>();
        settings.GetValue<string>(DrnContextDefaultsAttribute.CompatibilityMajorVersionKey).Returns(invalidMajor);
        using var provider = new ServiceCollection().AddSingleton(settings).BuildServiceProvider();
        var optionsBuilder = new DbContextOptionsBuilder<TestContextWithDefaults>();
        var defaults = new DrnContextDefaultsAttribute();

        var act = () => optionsBuilder.UseNpgsql("Host=localhost;Database=test",
            npgsql => defaults.ConfigureNpgsqlOptions<TestContextWithDefaults>(npgsql, provider));

        act.Should().Throw<ConfigurationException>().WithMessage("*PostgreSql:CompatibilityMajorVersion*");

        var envAct = () => DrnContextDefaultsAttribute.GetCompatibilityMajorVersion(null, _ => invalidMajor);
        envAct.Should().Throw<ConfigurationException>().WithMessage("*PostgreSql:CompatibilityMajorVersion*");
    }
}

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public class CustomDataSourceAttribute : NpgsqlDbContextOptionsAttribute
{
    public override void ConfigureNpgsqlDataSource<TContext>(NpgsqlDataSourceBuilder builder, IServiceProvider? serviceProvider)
    {
        builder.ConnectionStringBuilder.ApplicationName = "CustomApp";
        builder.ConnectionStringBuilder.CommandTimeout = 42;
    }
}

[CustomDataSource]
public class TestContextWithCustomAttribute : DbContext
{
    public TestContextWithCustomAttribute(DbContextOptions<TestContextWithCustomAttribute> options) : base(options)
    {
    }
}

[DrnContextDefaults]
public class TestContextWithDefaults : DbContext
{
    public TestContextWithDefaults(DbContextOptions<TestContextWithDefaults> options) : base(options)
    {
    }
}

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public class RepeatableOptionsAttribute : NpgsqlDbContextOptionsAttribute;

[DrnContextPerformanceDefaults, CustomDataSource]
public class BaseOptionsContext(DbContextOptions options) : DbContext(options);

[DrnContextPerformanceDefaults(maxPoolSize: 50)]
public class DerivedOptionsContext(DbContextOptions options) : BaseOptionsContext(options);

[RepeatableOptions, RepeatableOptions]
public class RepeatedOptionsContext(DbContextOptions options) : DbContext(options);

[RepeatableOptions]
public class BaseRepeatableOptionsContext(DbContextOptions options) : DbContext(options);

[RepeatableOptions]
public class DerivedRepeatableOptionsContext(DbContextOptions options) : BaseRepeatableOptionsContext(options);
