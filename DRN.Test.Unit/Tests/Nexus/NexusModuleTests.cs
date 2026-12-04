using DRN.Nexus.Hosted;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Nexus;

public class NexusModuleTests
{
    [Theory]
    [DataInlineUnit]
    public void Nexus_Identity_Options_Should_Be_Independent_Per_Instance(DrnTestContextUnit context, IAppSettings settings)
    {
        context.ServiceCollection.AddNexusHostedServices(settings);
        var factory = context.GetRequiredService<IOptionsFactory<IdentityOptions>>();
        var first = factory.Create(Options.DefaultName);
        var second = factory.Create(Options.DefaultName);

        second.User.Should().NotBeSameAs(first.User);
        second.Password.Should().NotBeSameAs(first.Password);
        second.Lockout.Should().NotBeSameAs(first.Lockout);
        second.Stores.Should().NotBeSameAs(first.Stores);
        second.Tokens.Should().NotBeSameAs(first.Tokens);
        second.User.RequireUniqueEmail.Should().BeTrue();
        second.Password.RequiredLength.Should().Be(8);
        second.Lockout.MaxFailedAccessAttempts.Should().Be(3);
    }
}
