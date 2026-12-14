using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth;
using DRN.Nexus.Hosted;
using DRN.Nexus.Hosted.Settings;
using DRN.Nexus.Domain.NexusIdentity.Users;
using DRN.Nexus.Infra.Databases.NexusIdentity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Nexus;

public class NexusModuleTests
{
    [Theory]
    [DataInlineUnit]
    public void Data_Protection_Should_Trim_The_Key_Directory(DrnTestContextUnit context, IAppSettings settings)
    {
        var directory = Path.Combine(context.GetTempPath(), "keys");
        settings.GetValue<string>("DataProtection:KeyDirectory").Returns($"  {directory}  ");
        context.ServiceCollection.AddNexusHostedServices(settings);

        var options = context.GetRequiredService<IOptions<KeyManagementOptions>>().Value;
        options.XmlRepository.Should().BeOfType<FileSystemXmlRepository>().Which.Directory.FullName.Should().Be(directory);
    }

    [Theory]
    [DataInlineUnit]
    public void Data_Protection_Should_Reject_A_Relative_Key_Directory(DrnTestContextUnit context, IAppSettings settings)
    {
        settings.GetValue<string>("DataProtection:KeyDirectory").Returns("  keys  ");
        var register = () => context.ServiceCollection.AddNexusHostedServices(settings);
        register.Should().Throw<ConfigurationException>().WithMessage("*DataProtection:KeyDirectory*");
    }

    [Theory]
    [DataInlineUnit((string?)null, (string?)null, "DRN.Nexus.Identity")]
    [DataInlineUnit("", "   ", "DRN.Nexus.Identity")]
    [DataInlineUnit("   ", "  DRN.Nexus.Custom  ", "DRN.Nexus.Custom")]
    public void AddNexusHostedServices_Should_Configure_DataProtection_Application_Discriminator(
        DrnTestContextUnit context, string? thumbprint, string? applicationName, string expectedDiscriminator, IAppSettings settings)
    {
        settings.GetValue<string>("DataProtection:ApplicationName").Returns(applicationName);
        settings.GetValue<string>("DataProtection:CertificateThumbprint").Returns(thumbprint);
        context.ServiceCollection.AddNexusHostedServices(settings);

        var dataProtectionOptions = context.GetRequiredService<IOptions<DataProtectionOptions>>().Value;
        dataProtectionOptions.ApplicationDiscriminator.Should().Be(expectedDiscriminator);
    }

    [Theory]
    [DataInlineUnit]
    public void AddNexusHostedServices_Should_Reject_Unknown_CertificateThumbprint_At_Registration(
        DrnTestContextUnit context, IAppSettings settings)
    {
        const string thumbprint = "0123456789ABCDEF0123456789ABCDEF01234567";
        settings.GetValue<string>("DataProtection:CertificateThumbprint").Returns($"  {thumbprint}  ");

        var register = () => context.ServiceCollection.AddNexusHostedServices(settings);

        register.Should().Throw<InvalidOperationException>().WithMessage($"*'{thumbprint}'*");
    }

    [Theory]
    [DataInlineUnit(false, "missing-key-directory", false)]
    [DataInlineUnit(false, "configured-key-directory", true)]
    [DataInlineUnit(false, "custom-repository", true)]
    [DataInlineUnit(false, "custom-validator", true)]
    [DataInlineUnit(true, "missing-key-directory", true)]
    public async Task Startup_Should_Require_Persistent_DataProtection_Repository_Outside_Development(
        DrnTestContextUnit context, bool isDevelopment, string mode, bool valid, IAppSettings settings)
    {
        const string privateSeed = "WQ4NQf!kB7sXUS28GrHk!Km9yLVqwP64JstdR_8U1s9cuZ6jNYw0bn3QKx2x8H";
        settings.IsDevelopmentEnvironment.Returns(isDevelopment);
        if (mode == "configured-key-directory")
            settings.GetValue<string>("DataProtection:KeyDirectory").Returns(Path.Combine(context.GetTempPath(), "keys"));

        context.ServiceCollection.AddNexusHostedServices(settings);
        context.ServiceCollection.AddSingleton(new NexusIdentityConfig());
        context.ServiceCollection.AddSingleton<IAppSecuritySettings>(new AppSecuritySettings(new DrnAppFeatures { SeedKey = privateSeed }));
        context.ServiceCollection.AddSingleton(Substitute.For<IEmailSender<NexusUser>>());
        context.ServiceCollection.AddScoped<IUserStore<NexusUser>>(_ =>
            Substitute.For<IIdentityAttemptStore<NexusUser>, IStagedIdentityStore<NexusUser>>());
        context.ServiceCollection.Configure<KeyManagementOptions>(keys =>
        {
            keys.XmlEncryptor = Substitute.For<IXmlEncryptor>();
            if (mode == "custom-repository")
                keys.XmlRepository = Substitute.For<IXmlRepository>();
        });
        if (mode == "custom-validator")
            context.ServiceCollection.Configure<DrnIdentityOptions>(options => options.ValidateDataProtection = _ => { });

        await using var provider = context.ServiceCollection.BuildServiceProvider();
        var checks = provider.GetServices<IDrnStartupCheck>().ToArray();
        var hostedChecks = provider.GetServices<IHostedService>().OfType<IDrnStartupCheck>().ToArray();
        hostedChecks.Should().Contain(checks[0]);

        Func<Task> validateAll = async () =>
        {
            foreach (var check in checks)
                await check.ValidateAsync(TestContext.Current.CancellationToken);
        };

        if (valid)
            await validateAll.Should().NotThrowAsync();
        else
            await validateAll.Should().ThrowAsync<ConfigurationException>().WithMessage("*Data Protection*");
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Startup_Should_Require_Email_Delivery(
        DrnTestContextUnit context, bool customSender, IAppSettings settings)
    {
        context.ServiceCollection.AddNexusHostedServices(settings);
        context.ServiceCollection.Should().Contain(descriptor =>
            descriptor.ServiceType == typeof(IUserStore<NexusUser>) &&
            descriptor.ImplementationType == typeof(DrnProtectedUserStore<NexusUser, IdentityRole, NexusIdentityContext, string>));
        if (customSender)
            context.ServiceCollection.AddSingleton(Substitute.For<IEmailSender<NexusUser>>());

        Func<Task> validate = () => IdentityEmailDelivery.ValidateAsync<NexusUser>(context);
        if (!customSender)
            await validate.Should().ThrowAsync<ConfigurationException>().WithMessage("*email sender*");
        else
            await validate.Should().NotThrowAsync();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public void Nexus_Identity_Options_Should_Be_Independent_Per_Instance(DrnTestContextUnit context, bool requirePhone, IAppSettings settings)
    {
        context.ServiceCollection.AddNexusHostedServices(settings);
        if (requirePhone)
            context.ServiceCollection.AddSingleton(new NexusIdentityConfig { RequireConfirmedPhoneNumber = true });
        var factory = context.GetRequiredService<IOptionsFactory<IdentityOptions>>();
        var first = factory.Create(Options.DefaultName);
        var second = factory.Create(Options.DefaultName);

        second.User.Should().NotBeSameAs(first.User);
        second.Password.Should().NotBeSameAs(first.Password);
        second.Lockout.Should().NotBeSameAs(first.Lockout);
        second.Stores.Should().NotBeSameAs(first.Stores);
        second.Tokens.Should().NotBeSameAs(first.Tokens);
        second.User.RequireUniqueEmail.Should().BeTrue();
        second.SignIn.RequireConfirmedEmail.Should().BeTrue();
        second.SignIn.RequireConfirmedPhoneNumber.Should().Be(requirePhone);
        second.Password.RequiredLength.Should().Be(8);
        second.Lockout.MaxFailedAccessAttempts.Should().Be(5);
        second.Lockout.DefaultLockoutTimeSpan.Should().Be(TimeSpan.FromMinutes(5));
    }
}
