using DRN.Framework.Hosting.Identity;
using DRN.Framework.SharedKernel;
using Microsoft.Extensions.Hosting;

namespace DRN.Framework.Testing.Providers;

/// <summary>Controls the DRN Identity mail worker in a test host.</summary>
public static class IdentityMailWorker
{
    /// <summary>
    /// Permanently closes the host's Identity mail queue and waits for the started worker to finish.
    /// A timed-out sender can still be running when this returns. Wait for it separately before
    /// asserting final delivery counts. Cancellation during shutdown does not reopen the queue.
    /// </summary>
    public static async Task StopAndDrainAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        cancellationToken.ThrowIfCancellationRequested();
        var worker = GetWorker(services);
        if (worker.ExecuteTask == null)
            throw new InvalidOperationException("Start the Identity mail worker before draining the queue.");

        await worker.StopAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
    }

    internal static RegistrationEmailWorker GetWorker(IServiceProvider services) =>
        services.GetServices<IHostedService>().OfType<RegistrationEmailWorker>().SingleOrDefault()
        ?? throw ExceptionFor.Configuration("The test host has no DRN Identity mail worker. Register the Identity mail queue first.");
}
