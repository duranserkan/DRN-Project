using DRN.Framework.Hosting.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Hosting;

namespace DRN.Test.Unit.Tests.Framework.Testing.Providers;

public class IdentityMailWorkerTests
{
    [Fact]
    public async Task Shutdown_Should_Close_Admission_And_Wait_For_Accepted_Mail_Without_Stopping_Other_Services()
    {
        const string email = "recipient@example.test";
        using var users = IdentityManagerSubstitutes.CreateUserManager<IdentityUser>();
        var user = new IdentityUser { Email = email, EmailConfirmed = true };
        users.FindByEmailAsync(email).Returns(user);
        users.IsEmailConfirmedAsync(user).Returns(true);
        users.GetEmailAsync(user).Returns(email);
        users.GeneratePasswordResetTokenAsync(user).Returns("test-token");
        var sender = Substitute.For<IEmailSender<IdentityUser>>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sender.SendPasswordResetCodeAsync(user, email, Arg.Any<string>()).Returns(_ =>
        {
            started.TrySetResult();
            return release.Task;
        });
        var other = Substitute.For<IHostedService>();
        var services = new ServiceCollection().AddSingleton(users).AddSingleton(sender).AddSingleton(other);
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        var cancellationToken = TestContext.Current.CancellationToken;
        IdentityEmailDelivery.QueuePasswordResetCode<IdentityUser>(http, email).Should().Be(IdentityEmailAdmission.Acknowledged);
        await IdentityMailWorker.GetWorker(provider).StartAsync(cancellationToken);

        var shutdown = IdentityMailWorker.StopAndDrainAsync(provider, cancellationToken);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            shutdown.IsCompleted.Should().BeFalse();
            IdentityEmailDelivery.QueuePasswordResetCode<IdentityUser>(http, email).Should().Be(IdentityEmailAdmission.QueueUnavailable);
        }
        finally
        {
            release.TrySetResult();
            await shutdown.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }

        await sender.Received(1).SendPasswordResetCodeAsync(user, email, Arg.Any<string>());
        await other.DidNotReceive().StopAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Unstarted_Worker_And_PreCanceled_Shutdown_Should_Leave_Admission_Open()
    {
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();
        var cancellationToken = TestContext.Current.CancellationToken;
        Func<Task> stop = () => IdentityMailWorker.StopAndDrainAsync(provider, cancellationToken);
        await stop.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Start the Identity mail worker*");

        await IdentityMailWorker.GetWorker(provider).StartAsync(cancellationToken);
        Func<Task> canceled = () => IdentityMailWorker.StopAndDrainAsync(provider, new CancellationToken(canceled: true));
        await canceled.Should().ThrowAsync<OperationCanceledException>();
        using var reservation = IdentityEmailDelivery.ReserveRegistration(new DefaultHttpContext { RequestServices = provider });
        reservation.Admission.Should().Be(IdentityEmailAdmission.Acknowledged);
        await stop();
    }

    [Fact]
    public async Task Missing_Worker_Should_Report_The_Registration_Error()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        Func<Task> stop = () => IdentityMailWorker.StopAndDrainAsync(provider, TestContext.Current.CancellationToken);
        await stop.Should().ThrowAsync<ConfigurationException>().WithMessage("*Identity mail worker*");
    }
}
