using DRN.Framework.Hosting.Identity;
using Microsoft.Extensions.Hosting;

namespace DRN.Test.Unit.Tests.Sample.Identity;

public class SampleIdentityTestSupportTests
{
    [Fact]
    public async Task Callback_Failure_Should_Close_Only_The_Mail_Worker()
    {
        var other = Substitute.For<IHostedService>();
        var services = new ServiceCollection().AddSingleton(other);
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();
        var failure = new InvalidOperationException("Callback failed.");

        Func<Task> complete = () => SampleIdentityTestSupport.CompleteMailAsync(provider, () => Task.FromException(failure));

        (await complete.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        using var reservation = IdentityEmailDelivery.ReserveRegistration(new DefaultHttpContext { RequestServices = provider });
        reservation.Admission.Should().Be(IdentityEmailAdmission.QueueUnavailable);
        await other.DidNotReceive().StartAsync(Arg.Any<CancellationToken>());
        await other.DidNotReceive().StopAsync(Arg.Any<CancellationToken>());
    }
}
