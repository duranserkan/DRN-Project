using System.Collections.Concurrent;
using System.Net.Http.Json;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.EntityFrameworkCore;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Sample.Pages.User;

public class RegistrationTests
{
    [Theory]
    [DataInline]
    public async Task Concurrent_Registrations_Should_Acknowledge_Both_And_Send_One_Confirmation(DrnTestContext context)
    {
        var credentials = CredentialsProvider.GenerateCredentials();
        var email = credentials.EmailAddress;
        var cancellationToken = TestContext.Current.CancellationToken;
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var deliveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sender.SendConfirmationLinkAsync(Arg.Any<SampleUser>(), email, Arg.Any<string>()).Returns(_ =>
        {
            deliveryStarted.TrySetResult();
            return releaseDelivery.Task;
        });
        var bothValidated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrivals = new ConcurrentBag<string>();
        var afterUniquenessCheck = Substitute.For<IUserValidator<SampleUser>>();
        afterUniquenessCheck.ValidateAsync(Arg.Any<UserManager<SampleUser>>(), Arg.Any<SampleUser>()).Returns(async call =>
        {
            var user = call.Arg<SampleUser>();
            if (user.Email == email)
            {
                arrivals.Add(user.Id);
                if (arrivals.Count == 2) bothValidated.TrySetResult();
                await bothValidated.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
            return IdentityResult.Success;
        });
        context.AddToConfiguration("Identity:InitialSystemAdminEmail", "");
        await using (var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            PageTestHelper.AddStubEmailSender(services, sender);
            services.AddSingleton(afterUniquenessCheck);
        })))
        {
            await context.ContainerContext.BindExternalDependenciesAsync();
            using var client = application.CreateClient(new() { AllowAutoRedirect = false });
            var route = Get.Endpoint.User.Identity.RegisterController.Register.RoutePattern;
            var registration = new RegisterEmailRequest { Email = email };
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                await Task.WhenAll(RegisterAsync(), RegisterAsync());
                arrivals.Should().HaveCount(2).And.OnlyHaveUniqueItems();
                await deliveryStarted.Task.WaitAsync(deadline.Token);
            }
            finally { releaseDelivery.TrySetResult(); }

            using var scope = application.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            (await users.Users.CountAsync(user => user.Email == email, cancellationToken)).Should().Be(1);

            async Task RegisterAsync()
            {
                using var response = await client.PostAsJsonAsync(route, registration, deadline.Token);
                response.StatusCode.Should().Be(HttpStatusCode.OK);
                (await response.Content.ReadAsStringAsync(deadline.Token)).Should().BeEmpty();
            }
        }
        await sender.Received(1).SendConfirmationLinkAsync(Arg.Any<SampleUser>(), email, Arg.Any<string>());
    }

    [Theory]
    [DataInline(false, false)]
    [DataInline(true, false)]
    [DataInline(false, true)]
    [DataInline(true, true)]
    public async Task Setup_And_Public_Registration_Should_Share_Resend_Admissions(DrnTestContext context, bool confirmed, bool callerLimitReached)
    {
        var credentials = CredentialsProvider.GenerateCredentials();
        var email = credentials.EmailAddress;
        context.AddToConfiguration("Identity:InitialSystemAdminEmail", email);
        var cancellationToken = TestContext.Current.CancellationToken;
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var ordinary = CredentialsProvider.GenerateCredentials().EmailAddress;
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
            PageTestHelper.AddStubEmailSender(services, sender)));
        await InitialSetupDatabase.PrepareAsync(context, application, grantsAdmin: false);
        await using (application)
        {
            using var client = application.CreateClient(new() { AllowAutoRedirect = false });
            using var scope = application.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            (await users.CreateAsync(new SampleUser { UserName = email, Email = email, EmailConfirmed = confirmed })).Succeeded.Should().BeTrue();
            var register = Get.Endpoint.User.Identity.RegisterController;
            if (callerLimitReached)
            {
                for (var i = 0; i < 5; i++)
                {
                    using var resend = await client.PostAsJsonAsync(register.ResendConfirmationEmail.RoutePattern,
                        new ResendConfirmationEmailRequest { Email = $"pending-{i}@example.test" }, cancellationToken);
                    resend.StatusCode.Should().Be(HttpStatusCode.OK);
                }
            }

            foreach (var address in new[] { ordinary, email })
            {
                using var valid = await client.PostAsJsonAsync(register.Register.RoutePattern, new RegisterEmailRequest { Email = address }, cancellationToken);
                valid.StatusCode.Should().Be(HttpStatusCode.OK);
                (await valid.Content.ReadAsStringAsync(cancellationToken)).Should().BeEmpty();
                using var repeated = await PageTestHelper.PostFormAsync(client, Get.Page.User.Register, new() { ["Input.Email"] = address });
                repeated.StatusCode.Should().Be(HttpStatusCode.SeeOther);
                repeated.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Login);
                (await client.GetStringAsync(repeated.Headers.Location, cancellationToken)).Should().Contain("Check your inbox for account instructions.");
            }
            using var setup = await PageTestHelper.PostFormAsync(client, Get.Page.System.Setup, new() { ["Email"] = email });
            setup.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            (await users.Users.AnyAsync(user => user.Email == ordinary, cancellationToken)).Should().Be(!callerLimitReached);
            await InitialSetupDatabase.AssertUnclaimedAsync(application.Services);
        }

        await sender.Received(callerLimitReached ? 0 : 1).SendConfirmationLinkAsync(Arg.Any<SampleUser>(), ordinary, Arg.Any<string>());
        await sender.Received(!callerLimitReached && confirmed ? 1 : 0)
            .SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), email, Arg.Any<string>());
        await sender.Received(!callerLimitReached && !confirmed ? 1 : 0)
            .SendConfirmationLinkAsync(Arg.Any<SampleUser>(), email, Arg.Any<string>());
    }

    [Theory]
    [DataInline]
    public async Task Full_Mail_Queue_Should_Preserve_Forms_And_Allow_Registration_On_Retry(DrnTestContext context)
    {
        var admin = CredentialsProvider.GenerateCredentials().EmailAddress;
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        context.AddToConfiguration("Identity:InitialSystemAdminEmail", admin);
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var delivery = PageTestHelper.CaptureConfirmationLink(sender, email);
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
            PageTestHelper.AddStubEmailSender(services, sender)));
        await InitialSetupDatabase.PrepareAsync(context, application, grantsAdmin: false);
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        var held = new List<IdentityMailReservation>();
        var cancellationToken = TestContext.Current.CancellationToken;
        string retryToken;
        try
        {
            // Hold admissions from independent callers without submitting any mail.
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var http = new DefaultHttpContext { RequestServices = application.Services };
                http.Connection.RemoteIpAddress = IPAddress.Parse($"2001:db8:{held.Count + 1:x}::1");
                var reservation = IdentityEmailDelivery.ReserveRegistration(http);
                held.Add(reservation);
                if (reservation.Admission == IdentityEmailAdmission.QueueUnavailable) break;
                reservation.Suppressed.Should().BeFalse();
            }

            // Full-queue rejections precede caller admission, so this caller can still retry.
            await AssertUnavailableAsync(Get.Page.System.Setup, admin);
            await AssertUnavailableAsync(Get.Page.System.Setup, email);
            await AssertUnavailableAsync(Get.Page.User.ResendConfirmationEmail, email);
            await AssertUnavailableAsync(Get.Page.User.ForgotPassword, email);
            retryToken = await AssertUnavailableAsync(Get.Page.User.Register, email, "Input.Email");

            using var api = await client.PostAsJsonAsync(Get.Endpoint.User.Identity.RegisterController.Register.RoutePattern,
                new RegisterEmailRequest { Email = email }, cancellationToken);
            api.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            using var scope = application.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            (await users.FindByEmailAsync(admin) == null).Should().BeTrue();
            (await users.FindByEmailAsync(email) == null).Should().BeTrue();
            sender.ReceivedCalls().Any().Should().BeFalse();
        }
        finally
        {
            foreach (var reservation in held) reservation.Dispose();
        }

        using var retry = await PageTestHelper.PostFormAsync(client, Get.Page.User.Register, new() { ["Input.Email"] = email }, retryToken);
        retry.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        retry.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Login);
        await delivery.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        await IdentityMailWorker.StopAndDrainAsync(application.Services, cancellationToken);
        sender.ReceivedCalls().Count().Should().Be(1);
        using var verify = application.Services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        (await persisted.Users.CountAsync(user => user.Email == email, cancellationToken)).Should().Be(1);

        async Task<string> AssertUnavailableAsync(string path, string address, string field = "Email")
        {
            using var response = await PageTestHelper.PostFormAsync(client, path, new() { [field] = address });
            response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "{0} must fail before account lookup", path);
            var form = PageTestHelper.ReadEmailForm(await response.Content.ReadAsStringAsync(cancellationToken), field);
            form.Attributes.Contains("method=\"post\"", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
            if (form.Attributes.Contains("action=", StringComparison.OrdinalIgnoreCase))
                form.Attributes.Contains($"action=\"{path}\"", StringComparison.Ordinal).Should().BeTrue();
            form.Body.Contains("Email is temporarily unavailable. Please try again in a few minutes.", StringComparison.Ordinal)
                .Should().BeTrue("{0} must show the same retry guidance for every address", path);
            form.Body.Contains($"value=\"{address}\"", StringComparison.Ordinal).Should().BeTrue();
            return RazorPageForm.ReadAntiforgeryToken(form.Body);
        }
    }
}
