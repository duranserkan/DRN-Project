using Microsoft.Extensions.Configuration.Memory;
using Testcontainers.Mailpit;

namespace DRN.Framework.Testing.Contexts.Mailpit;

public sealed class MailpitContext(DrnTestContext testContext)
{
    /// <summary>Start an isolated inbox and configure SMTP before creating the test host.</summary>
    public async Task<MailpitInbox> StartAsync(MailpitContainerSettings? settings = null, CancellationToken cancellationToken = default)
    {
        var container = BuildContainer(settings ?? new MailpitContainerSettings(), reuse: false);
        testContext.ContainerContext.AddContainer(container);
        await container.StartAsync(cancellationToken);
        var inbox = new MailpitInbox(container);
        testContext.AddToConfiguration(new MemoryConfigurationSource { InitialData = inbox.SmtpConfiguration() });
        return inbox;
    }

    internal static MailpitContainer BuildContainer(MailpitContainerSettings settings, bool reuse)
    {
        var builder = new MailpitBuilder(settings.GetImageTag())
            .WithPortBinding(settings.SmtpHostPort, MailpitBuilder.SmtpPort)
            .WithPortBinding(settings.WebHostPort, MailpitBuilder.WebPort)
            .WithLabel("drn.mailpit.binding", "loopback")
            .WithCreateParameterModifier(parameters =>
            {
                var ports = parameters.HostConfig?.PortBindings
                            ?? throw new InvalidOperationException("Mailpit requires loopback port bindings.");
                foreach (var binding in ports.Values.SelectMany(bindings => bindings))
                    binding.HostIP = "127.0.0.1";
            });
        if (reuse)
            builder = builder.WithReuse(true);
        return builder.Build();
    }
}
