using DRN.Nexus.Hosted;
using DRN.Nexus.Hosted.Settings;
using DRN.Nexus.Domain.NexusIdentity.Users;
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
        if (customSender)
        {
            context.ServiceCollection.AddSingleton(new SmtpEmailSettings
            {
                FromAddress = "noreply@example.test", Host = "smtp.example.test", Port = 587
            });
            context.ServiceCollection.AddSingleton(Substitute.For<IEmailSender<NexusUser>>());
        }

        Func<Task> validate = () => IdentityEmailDelivery.ValidateAsync<NexusUser>(context);
        if (!customSender)
            await validate.Should().ThrowAsync<ConfigurationException>().WithMessage("*Smtp:FromAddress*");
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
        second.Lockout.MaxFailedAccessAttempts.Should().Be(3);
    }
}
