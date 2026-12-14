using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Hosting;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public class IdentityStorageCheckTests
{
    [Theory]
    [DataInlineUnit(DrnAppFeatures.DefaultSeedKey)]
    [DataInlineUnit(DrnAppFeatures.SampleSeedKey)]
    [DataInlineUnit("weak")]
    public async Task Standalone_Identity_Should_Reject_Public_Or_Weak_Seeds(string seed)
    {
        var services = new ServiceCollection().AddOptions();
        services.AddSingleton<IAppSecuritySettings>(new AppSecuritySettings(new DrnAppFeatures { SeedKey = seed }));
        await using var provider = services.BuildServiceProvider();
        var check = new IdentityStorageCheck<IdentityUser>(provider);
        Func<Task> validate = () => check.ValidateAsync(TestContext.Current.CancellationToken);
        var failure = await validate.Should().ThrowAsync<ConfigurationException>().WithMessage("*private*seed*");
        failure.Which.Message.Should().NotContain(seed);
    }

    [Theory]
    [DataInlineUnit("implicit-repo-without-encryptor", false)]
    [DataInlineUnit("implicit-repo-with-encryptor", false)]
    [DataInlineUnit("explicit-repo-without-encryptor", false)]
    [DataInlineUnit("explicit-repo-and-encryptor", true)]
    public async Task Production_Identity_Should_Require_Explicit_Persistence_And_Encryption(
        DrnTestContextUnit context, string mode, bool valid)
    {
        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns(Environments.Production);
        var services = new ServiceCollection();
        services.AddSingleton(environment);
        var protection = services.AddDataProtection();
        if (mode is "explicit-repo-without-encryptor" or "explicit-repo-and-encryptor")
            protection.PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(context.GetTempPath(), "keys")));
        if (mode is "implicit-repo-with-encryptor" or "explicit-repo-and-encryptor")
            services.Configure<KeyManagementOptions>(keys => keys.XmlEncryptor = Substitute.For<IXmlEncryptor>());
        services.AddScoped<IUserStore<IdentityUser>>(_ =>
            Substitute.For<IIdentityAttemptStore<IdentityUser>, IStagedIdentityStore<IdentityUser>>());

        await using var provider = services.BuildServiceProvider();
        var check = new IdentityStorageCheck<IdentityUser>(provider);
        Func<Task> validate = () => check.ValidateAsync(TestContext.Current.CancellationToken);
        if (valid)
            await validate.Should().NotThrowAsync();
        else
            await validate.Should().ThrowAsync<ConfigurationException>().WithMessage("*Data Protection*");
    }

    [Theory]
    [DataInlineUnit("plaintext", "*Data Protection*")]
    [DataInlineUnit("ephemeral", "*Data Protection*")]
    [DataInlineUnit("missing-attempts", "*attempt store*")]
    [DataInlineUnit("missing-staging", "*staged updates*")]
    public async Task Production_Identity_Should_Reject_Incomplete_Storage(string missing, string expected)
    {
        var services = new ServiceCollection();
        services.Configure<KeyManagementOptions>(keys =>
        {
            keys.XmlRepository = Substitute.For<IXmlRepository>();
            keys.XmlEncryptor = missing == "plaintext" ? new NullXmlEncryptor() : Substitute.For<IXmlEncryptor>();
        });
        services.AddSingleton<IDataProtectionProvider>(missing == "ephemeral"
            ? new EphemeralDataProtectionProvider() : Substitute.For<IDataProtectionProvider>());
        services.AddScoped<IUserStore<IdentityUser>>(_ => missing switch
        {
            "missing-attempts" => Substitute.For<IStagedIdentityStore<IdentityUser>>(),
            "missing-staging" => Substitute.For<IIdentityAttemptStore<IdentityUser>>(),
            _ => Substitute.For<IIdentityAttemptStore<IdentityUser>, IStagedIdentityStore<IdentityUser>>()
        });
        await using var provider = services.BuildServiceProvider();
        var check = new IdentityStorageCheck<IdentityUser>(provider);
        Func<Task> validate = () => check.ValidateAsync(TestContext.Current.CancellationToken);
        await validate.Should().ThrowAsync<ConfigurationException>().WithMessage(expected);
    }

    [Theory]
    [DataInlineUnit(ServiceLifetime.Transient)]
    [DataInlineUnit(ServiceLifetime.Singleton)]
    public async Task Production_Identity_Should_Reject_Stores_Without_Request_Isolation(ServiceLifetime lifetime)
    {
        IServiceCollection services = new ServiceCollection();
        services.Configure<DrnIdentityOptions>(options => options.ValidateDataProtection = _ => { });
        services.Add(ServiceDescriptor.Describe(typeof(IUserStore<IdentityUser>),
            _ => Substitute.For<IIdentityAttemptStore<IdentityUser>, IStagedIdentityStore<IdentityUser>>(), lifetime));
        await using var provider = services.BuildServiceProvider();
        var check = new IdentityStorageCheck<IdentityUser>(provider);
        Func<Task> validate = () => check.ValidateAsync(TestContext.Current.CancellationToken);
        await validate.Should().ThrowAsync<ConfigurationException>().WithMessage("*scoped IUserStore*");
    }

    [Fact]
    public async Task Storage_Validation_Should_Run_Once_Across_Both_Startup_Paths()
    {
        var services = new ServiceCollection();
        var validations = 0;
        services.AddDrnIdentityApiEndpoints<IdentityUser>();
        services.Configure<DrnIdentityOptions>(options => options.ValidateDataProtection = _ => validations++);
        services.AddScoped<IUserStore<IdentityUser>>(_ => Substitute.For<IIdentityAttemptStore<IdentityUser>, IStagedIdentityStore<IdentityUser>>());
        await using var provider = services.BuildServiceProvider();
        var check = provider.GetServices<IDrnStartupCheck>().OfType<IdentityStorageCheck<IdentityUser>>().Single();
        var hosted = provider.GetServices<IHostedService>().OfType<IdentityStorageCheck<IdentityUser>>().Single();

        await check.ValidateAsync(TestContext.Current.CancellationToken);
        await hosted.StartAsync(TestContext.Current.CancellationToken);

        validations.Should().Be(1);
    }
}
