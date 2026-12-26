using System.Net.Http.Json;
using System.Text;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class IdentityPasswordEndpointTests
{
    [Theory]
    [DataInline]
    public async Task The_Same_Worker_Should_Retry_Failed_Confirmation_And_Cool_Down_Delivered_Setup(DrnTestContext context)
    {
        var pending = CredentialsProvider.GenerateCredentials().EmailAddress;
        var confirmed = CredentialsProvider.GenerateCredentials().EmailAddress;
        var cancellationToken = TestContext.Current.CancellationToken;
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var setupSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retried = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sender.SendConfirmationLinkAsync(Arg.Any<SampleUser>(), pending, Arg.Any<string>()).Returns(
            _ => Task.FromException(new IOException("Delivery unavailable")),
            _ => { retried.TrySetResult(); return Task.CompletedTask; });
        sender.SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), confirmed, Arg.Any<string>())
            .Returns(_ => { setupSent.TrySetResult(); return Task.CompletedTask; });
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services => PageTestHelper.AddStubEmailSender(services, sender)));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        (await users.CreateAsync(new SampleUser { UserName = pending, Email = pending })).Succeeded.Should().BeTrue();
        (await users.CreateAsync(new SampleUser { UserName = confirmed, Email = confirmed, EmailConfirmed = true })).Succeeded.Should().BeTrue();
        var register = Get.Endpoint.User.Identity.RegisterController;
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider, RequestAborted = cancellationToken };
        var origin = client.BaseAddress!;
        http.Request.Host = new HostString(origin.Authority);
        http.Request.Scheme = origin.Scheme;

        // The FIFO worker releases the preceding recipient before starting the next delivery.
        await ResendAsync();
        IdentityEmailDelivery.QueueRegistrationInstructions<SampleUser>(http, confirmed, register.ConfirmEmail, out _, includeAccountSetup: true)
            .Should().Be(IdentityEmailAdmission.Acknowledged);
        await setupSent.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        await ResendAsync();
        await retried.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        IdentityEmailDelivery.QueuePasswordResetCode<SampleUser>(http, confirmed, out var suppressed)
            .Should().Be(IdentityEmailAdmission.Acknowledged);
        suppressed.Should().BeTrue();
        await IdentityMailWorker.StopAndDrainAsync(application.Services, cancellationToken);
        await sender.Received(2).SendConfirmationLinkAsync(Arg.Any<SampleUser>(), pending, Arg.Any<string>());
        await sender.Received(1).SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), confirmed, Arg.Any<string>());

        async Task ResendAsync()
        {
            using var response = await client.PostAsJsonAsync(register.ResendConfirmationEmail.RoutePattern,
                new ResendConfirmationEmailRequest { Email = pending }, cancellationToken);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await response.Content.ReadAsStringAsync(cancellationToken)).Should().BeEmpty();
        }
    }

    [Theory]
    [DataInline(true)]
    [DataInline(false)]
    public async Task Anonymous_Recovery_Should_Return_Empty_Ok_When_A_Custom_Sender_Fails(DrnTestContext context, bool missingAccountResend)
    {
        var deliveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        sender.SendConfirmationLinkAsync(Arg.Any<SampleUser>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(_ =>
            {
                deliveryStarted.TrySetResult();
                return releaseDelivery.Task;
            });
        sender.SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns(Task.FromException(new System.Net.Mail.SmtpException("Relay unavailable")));
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services => PageTestHelper.AddStubEmailSender(services, sender)));
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var confirmedEmail = CredentialsProvider.GenerateCredentials().EmailAddress;
        var unconfirmedEmail = CredentialsProvider.GenerateCredentials().EmailAddress;
        (await users.CreateAsync(new SampleUser { UserName = confirmedEmail, Email = confirmedEmail, EmailConfirmed = true })).Succeeded.Should().BeTrue();
        (await users.CreateAsync(new SampleUser { UserName = unconfirmedEmail, Email = unconfirmedEmail, EmailConfirmed = false })).Succeeded.Should().BeTrue();

        var identity = Get.Endpoint.User.Identity;
        try
        {
            foreach (var recipient in new[] { confirmedEmail, unconfirmedEmail, $"missing-{Guid.NewGuid():N}@example.com" })
            {
                var known = recipient == confirmedEmail || recipient == unconfirmedEmail;
                if (known || !missingAccountResend)
                {
                    using var forgot = await client.PostAsJsonAsync(identity.PasswordController.Forgot.RoutePattern!, new ForgotPasswordRequest { Email = recipient });
                    forgot.StatusCode.Should().Be(HttpStatusCode.OK);
                    (await forgot.Content.ReadAsStringAsync()).Should().BeEmpty();
                }
                if (known || missingAccountResend)
                {
                    using var resend = await client.PostAsJsonAsync(identity.RegisterController.ResendConfirmationEmail.RoutePattern!,
                        new ResendConfirmationEmailRequest { Email = recipient }).WaitAsync(TimeSpan.FromSeconds(10));
                    resend.StatusCode.Should().Be(HttpStatusCode.OK);
                    (await resend.Content.ReadAsStringAsync()).Should().BeEmpty();
                }
            }
            await deliveryStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            releaseDelivery.TrySetException(new System.Net.Mail.SmtpException("Relay unavailable"));
        }
        await IdentityMailWorker.StopAndDrainAsync(application.Services, TestContext.Current.CancellationToken);
        await sender.Received(1).SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), confirmedEmail, Arg.Any<string>());
        await sender.DidNotReceive().SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), Arg.Is<string>(address => address != confirmedEmail), Arg.Any<string>());
        await sender.Received(1).SendConfirmationLinkAsync(Arg.Any<SampleUser>(), unconfirmedEmail, Arg.Any<string>());
        await sender.DidNotReceive().SendConfirmationLinkAsync(Arg.Any<SampleUser>(), Arg.Is<string>(address => address != unconfirmedEmail), Arg.Any<string>());
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Password_Endpoints_Should_Allow_Anonymous_Recovery_And_Validate_Requests(
        DrnTestContext context, bool suppressAutomaticValidation)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            services.Configure<ApiBehaviorOptions>(options => options.SuppressModelStateInvalidFilter = suppressAutomaticValidation);
            services.AddControllers().ConfigureApplicationPartManager(parts => parts.FeatureProviders.Add(new PasswordControllerProvider()));
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        var passwordEndpoints = Get.Endpoint.User.Identity.PasswordController;
        var forgotUrl = passwordEndpoints.Forgot.RoutePattern!;
        var resetUrl = passwordEndpoints.Reset.RoutePattern!;

        using var forgotResponse = await client.PostAsJsonAsync(forgotUrl, new ForgotPasswordRequest
        {
            Email = $"missing-{Guid.NewGuid():N}@example.com"
        });
        forgotResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        using var invalidForgotContent = new StringContent("{}", Encoding.UTF8, "application/json");
        using var invalidForgotResponse = await client.PostAsync(forgotUrl, invalidForgotContent);
        using var invalidForgotProblem = await ProblemDetailsAssertions.ReadProblemAsync(invalidForgotResponse, 400);
        invalidForgotProblem.RootElement.TryGetProperty("errors", out _).Should().BeTrue();

        using var invalidResetContent = new StringContent("{}", Encoding.UTF8, "application/json");
        using var invalidResetResponse = await client.PostAsync(resetUrl, invalidResetContent);
        using var invalidResetProblem = await ProblemDetailsAssertions.ReadProblemAsync(invalidResetResponse, 400);
        invalidResetProblem.RootElement.GetProperty("errors").EnumerateObject().Should().NotBeEmpty();

        using var resetResponse = await client.PostAsJsonAsync(resetUrl, new ResetPasswordRequest
        {
            Email = $"missing-{Guid.NewGuid():N}@example.com",
            ResetCode = "invalid-code",
            NewPassword = CredentialsProvider.Credentials.Password
        });
        await ProblemDetailsAssertions.AssertValidationErrorAsync(resetResponse, "InvalidToken");

        using var protectedResponse = await client.GetAsync("/Api/PasswordProbe/Protected");
        protectedResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Route("Api/PasswordProbe")]
    public sealed class PasswordProbeController : IdentityPasswordControllerBase<SampleUser>
    {
        [Authorize(Policy = AuthPolicy.Mfa)]
        [HttpGet("Protected")]
        public IActionResult Protected() => Ok();
    }

    private sealed class PasswordControllerProvider : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature) =>
            feature.Controllers.Add(typeof(PasswordProbeController).GetTypeInfo());
    }
}
