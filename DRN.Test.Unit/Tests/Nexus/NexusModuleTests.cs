using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Nexus.Hosted;
using DRN.Nexus.Hosted.Settings;
using DRN.Nexus.Domain.NexusIdentity.Users;
using DRN.Nexus.Infra.Databases.NexusIdentity;
using DRN.Framework.Hosting.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Nexus;

public class NexusModuleTests
{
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
