using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Scope;
using static DRN.Test.Unit.Tests.Framework.Hosting.Identity.IdentityUnitTestSupport;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sample.Hosted.Controllers.User;
using Sample.Hosted.Identity;
using Sample.Hosted.Settings;
using Sample.Domain.SampleIdentity.Users;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using IdentitySignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public partial class IdentityControllersUnitTests
{
    private static (IdentityRegisterControllerBase<SampleUser> Controller, RegistrationEmailQueue Queue, IUserAdminRepository Admins)
        CreateRegistrationController(DrnTestContextUnit services, UserManager<SampleUser> users, bool sample = false)
    {
        var queue = new RegistrationEmailQueue(clock: new DRN.Test.Utils.Testing.TestTimeProvider());
        var admins = Substitute.For<IUserAdminRepository>();
        services.ServiceCollection.AddSingleton(queue);
        services.ServiceCollection.AddSingleton(CreateSignInManager(users));
        services.ServiceCollection.AddSingleton<IUserStore<SampleUser>>(Substitute.For<IUserEmailStore<SampleUser>>());
        ScopeContext.InitializeForTest(services);
        users.SupportsUserEmail.Returns(true);
        IdentityRegisterControllerBase<SampleUser> controller = sample
            ? new SampleIdentityRegisterController(new InitialAdminRegistration(new IdentityConfig(), admins, users))
            : new BaseRegisterProbeController();
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } };
        return (controller, queue, admins);
    }

    [Theory]
    [DataInlineUnit]
    public async Task Registration_Without_Email_Store_Should_Fail_Before_Creating_An_Account(DrnTestContextUnit services)
    {
        using var users = CreateUserManager();
        var controller = CreateRegistrationController(services, users).Controller;
        users.SupportsUserEmail.Returns(false);
        Func<Task> register = () => controller.Register(new RegisterEmailRequest { Email = "new@example.org" });

        await register.Should().ThrowExactlyAsync<ConfigurationException>().WithMessage("*email support*");
        ScopeContext.Problem.Detail.Should().BeNull();
        await users.DidNotReceive().CreateAsync(Arg.Any<SampleUser>());
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Suppressed_Registration_Should_Not_Create_An_Account(DrnTestContextUnit services, bool sample)
    {
        using var users = CreateUserManager();
        var (controller, queue, admins) = CreateRegistrationController(services, users, sample);
        var http = controller.HttpContext;
        var log = ScopeContext.Log;
        http.Features.Set<IScopedLog>(log);
        for (var i = 0; i < 5; i++)
            queue.ReserveCaller(http).Should().Be(IdentityEmailAdmission.Acknowledged);

        var result = await controller.Register(new RegisterEmailRequest { Email = "new@example.org" });

        result.Should().BeOfType<Ok>();
        log.GetLogs()["IdentityMailSuppressionReason"].Should().Be("CallerLimit");
        http.Features.Get<IdentityMailReservation>().Should().BeNull();
        await users.DidNotReceive().CreateAsync(Arg.Any<SampleUser>());
        await admins.DidNotReceive().CreateRegistrationAsync(Arg.Any<SampleUser>());
    }

    [Theory]
    [DataInlineUnit("stored@example.com", true)]
    [DataInlineUnit("stored@example.com", false)]
    [DataInlineUnit(null, true)]
    [DataInlineUnit(null, false)]
    public async Task Register_Should_Use_Only_The_Persisted_Recipient(DrnTestContextUnit services, string? storedEmail, bool sample)
    {
        using var users = CreateUserManager();
        var confirmation = Substitute.For<IIdentityConfirmationService>();
        services.ServiceCollection.AddSingleton(confirmation);
        var (controller, queue, admins) = CreateRegistrationController(services, users, sample);
        admins.CreateRegistrationAsync(Arg.Any<SampleUser>()).Returns(IdentityResult.Success);
        users.GetEmailAsync(Arg.Any<SampleUser>()).Returns(storedEmail);
        users.CreateAsync(Arg.Any<SampleUser>()).Returns(IdentityResult.Success);

        var registration = new RegisterEmailRequest { Email = "input@example.com" };
        var result = await controller.Register(registration);
        await users.Received(sample ? 0 : 1).CreateAsync(Arg.Any<SampleUser>());
        await users.DidNotReceiveWithAnyArgs().CreateAsync(default!, default!);
        confirmation.ReceivedCalls().Should().BeEmpty();

        var queued = new List<string>();
        queue.Requests.Complete();
        await queue.Requests.RunAsync((request, _) =>
        {
            queued.Add(request.Email);
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan);
        if (storedEmail == null)
        {
            result.Should().BeOfType<ValidationProblem>();
            queued.Should().BeEmpty();
        }
        else
        {
            result.Should().BeOfType<Ok>();
            queued.Should().Equal(storedEmail);
        }
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Registration_Should_Only_Report_Dispatch_Failure_When_The_Queue_Rejects_The_Message(
        DrnTestContextUnit services, bool closedDuringWrite)
    {
        const string address = "owner@example.test";
        using var users = CreateUserManager();
        var (controller, queue, _) = CreateRegistrationController(services, users);
        users.GetEmailAsync(Arg.Any<SampleUser>()).Returns(address);
        users.CreateAsync(Arg.Any<SampleUser>()).Returns(_ =>
        {
            if (closedDuringWrite) queue.Requests.Complete();
            return IdentityResult.Success;
        });
        var http = controller.HttpContext;
        var log = ScopeContext.Log;
        http.Features.Set<IScopedLog>(log);
        if (!closedDuringWrite)
            queue.MarkDelivered(new RegistrationEmailKey(typeof(SampleUser), http.Request.Host, http.Request.PathBase.Value,
                string.Empty, address.ToUpperInvariant(), false));
        var capacity = queue.Requests.AvailableSlots;

        (await controller.Register(new RegisterEmailRequest { Email = address })).Should().BeOfType<Ok>();

        await users.Received(1).CreateAsync(Arg.Any<SampleUser>());
        queue.Requests.AvailableSlots.Should().Be(capacity);
        if (closedDuringWrite) log.EventReason.Should().Be("registration_dispatch_failed");
        else
        {
            log.GetLogs()["IdentityMailSuppressionReason"].Should().Be("RecipientCooldown");
            log.EventReason.Should().BeNull();
        }
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Default_Register_Should_Acknowledge_Duplicate_Identifiers_Without_Delivery(DrnTestContextUnit services, bool email)
    {
        using var users = CreateUserManager();
        var (controller, queue, _) = CreateRegistrationController(services, users);
        var address = "known@example.com";
        var errors = users.ErrorDescriber;
        users.CreateAsync(Arg.Any<SampleUser>()).Returns(IdentityResult.Failed(
            email ? errors.DuplicateEmail(address) : errors.DuplicateUserName(address)));
        (await controller.Register(new RegisterEmailRequest { Email = address })).Should().BeOfType<Ok>();
        queue.Requests.Complete();
        var delivered = false;
        await queue.Requests.RunAsync((_, _) => { delivered = true; return Task.CompletedTask; }, Timeout.InfiniteTimeSpan);
        delivered.Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Registration_Should_Reject_Invalid_Account_Names_And_Hide_Duplicates_In_Mixed_Errors(
        DrnTestContextUnit services, bool sample)
    {
        using var users = CreateUserManager();
        var (controller, _, admins) = CreateRegistrationController(services, users, sample);

        var invalid = await controller.Register(new RegisterEmailRequest { Email = "bad!name@example.com" });
        invalid.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey("InvalidEmail");
        await users.DidNotReceive().CreateAsync(Arg.Any<SampleUser>());
        await admins.DidNotReceive().CreateRegistrationAsync(Arg.Any<SampleUser>());

        const string email = "known@example.com";
        var errors = users.ErrorDescriber;
        var policy = new IdentityError { Code = "Policy", Description = "Registration is unavailable." };
        var mixed = IdentityResult.Failed(errors.DuplicateEmail(email), policy, errors.DuplicateUserName(email));
        var single = IdentityResult.Failed(policy);
        users.CreateAsync(Arg.Any<SampleUser>()).Returns(mixed, single);
        admins.CreateRegistrationAsync(Arg.Any<SampleUser>()).Returns(mixed, single);

        var known = await controller.Register(new RegisterEmailRequest { Email = email });
        var unknown = await controller.Register(new RegisterEmailRequest { Email = "unknown@example.com" });
        var visible = known.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors;
        visible.Keys.Should().Equal(policy.Code);
        visible[policy.Code].Should().Equal(policy.Description);
        visible.Should().BeEquivalentTo(unknown.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors);
    }

    [Theory]
    [DataInlineUnit]
    public async Task Confirmation_Should_Reject_Previously_Set_Passwords(DrnTestContextUnit services)
    {
        using var users = CreateUserManager();
        var user = new SampleUser { Id = "u-pending" };
        users.FindByIdAsync(user.Id).Returns(user);
        users.HasPasswordAsync(user).Returns(true);
        services.ServiceCollection.AddSingleton(CreateSignInManager(users));
        var controller = new BaseRegisterProbeController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.ApplyConfirmation(user.Id, IdentityApiHelper.EncodeToken("code"), null);

        result.Should().BeOfType<UnauthorizedHttpResult>();
        await users.DidNotReceiveWithAnyArgs().ConfirmEmailAsync(default!, default!);
    }

    [Theory]
    [DataInlineUnit]
    public async Task ResendConfirmationEmail_Should_Queue_All_Addresses_Before_Account_Lookup(DrnTestContextUnit services)
    {
        using var userManager = CreateUserManager();
        var confirmationService = Substitute.For<IIdentityConfirmationService>();
        services.ServiceCollection.AddSingleton(CreateSignInManager(userManager));
        services.ServiceCollection.AddSingleton(userManager);
        services.ServiceCollection.AddSingleton(Substitute.For<IUserStore<SampleUser>>());
        services.ServiceCollection.AddSingleton(confirmationService);
        services.ServiceCollection.AddSingleton<RegistrationEmailQueue>();
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "stored@example.com" };
        var confirmed = new SampleUser { Id = "u2", Email = "confirmed@example.com", EmailConfirmed = true };
        userManager.FindByEmailAsync(Arg.Any<string>()).Returns((SampleUser?)null);
        userManager.FindByEmailAsync("CALLER@EXAMPLE.COM").Returns(user);
        userManager.FindByEmailAsync("confirmed@example.com").Returns(confirmed);
        userManager.IsEmailConfirmedAsync(confirmed).Returns(true);
        userManager.GetEmailAsync(user).Returns("stored@example.com");

        var httpContext = new DefaultHttpContext { RequestServices = services };
        var controller = new SampleIdentityRegisterController(null!)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };

        string[] addresses = ["CALLER@EXAMPLE.COM", "confirmed@example.com", "unknown@example.com"];
        foreach (var address in addresses)
        {
            var result = await controller.ResendConfirmationEmail(new ResendConfirmationEmailRequest { Email = address });
            result.Should().BeOfType<Ok>();
        }
        await userManager.DidNotReceiveWithAnyArgs().FindByEmailAsync(default!);

        var suffix = $"@{new string('d', 60)}.{new string('d', 60)}.{new string('d', 60)}.example.org";
        string LegacyAddress(int length) => new string('a', length - suffix.Length) + suffix;
        foreach (var invalid in new[] { "missing-at", "user name@example.com", "Name <user@example.com>", LegacyAddress(257) })
        {
            var rejected = await controller.ResendConfirmationEmail(new ResendConfirmationEmailRequest { Email = invalid });
            rejected.Should().BeOfType<ValidationProblem>();
        }
        string[] legacy = [LegacyAddress(255), LegacyAddress(256)];
        foreach (var address in legacy)
            (await controller.ResendConfirmationEmail(new ResendConfirmationEmailRequest { Email = address })).Should().BeOfType<Ok>();
        var requests = services.GetRequiredService<RegistrationEmailQueue>().Requests;
        requests.Complete();
        var processed = new List<string>();
        await requests.RunAsync(async (request, _) =>
        {
            processed.Add(request.Email);
            (await request.DeliverAsync(httpContext)).Should().BeNull();
        }, Timeout.InfiniteTimeSpan);
        processed.Should().Equal(addresses.Concat(legacy));
        await confirmationService.Received(1).SendConfirmationEmailAsync(
            user, userManager, httpContext, controller.EmailEndpoint, "stored@example.com", false);
        await confirmationService.DidNotReceive().SendConfirmationEmailAsync(
            confirmed, Arg.Any<UserManager<SampleUser>>(), Arg.Any<HttpContext>(), Arg.Any<ApiEndpoint>(), Arg.Any<string>(), Arg.Any<bool>());
    }

    [Fact]
    public async Task Standalone_Resend_Should_Deliver_A_Confirmation_Link_Through_The_Host_Sender()
    {
        const string email = "recipient@example.test";
        var user = new SampleUser { Id = "user1", Email = email };
        using var users = CreateUserManager();
        users.FindByEmailAsync(email).Returns(user);
        users.GetEmailAsync(user).Returns(email);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.GenerateEmailConfirmationTokenAsync(user).Returns("confirmation-token");
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var services = new ServiceCollection().AddSingleton(users).AddSingleton(sender);
        IdentityEmailDelivery.RegisterResendQueue(services);
        var endpoint = new ApiEndpoint(typeof(SampleIdentityRegisterController), nameof(SampleIdentityRegisterController.ConfirmEmail));
        var route = new RouteEndpoint(static _ => Task.CompletedTask,
            RoutePatternFactory.Parse("/confirm"), 0,
            new EndpointMetadataCollection(new RouteNameMetadata(endpoint.EndpointName)), "Confirm");
        services.AddSingleton<EndpointDataSource>(new DefaultEndpointDataSource(route));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var http = new DefaultHttpContext { RequestServices = provider };
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("identity.example");
        http.Request.PathBase = "/accounts";
        IdentityEmailDelivery.QueueRegistrationInstructions<SampleUser>(http, email, endpoint).Should().Be(IdentityEmailAdmission.Acknowledged);
        provider.GetRequiredService<RegistrationEmailQueue>().Requests.Complete();
        var worker = provider.GetServices<IHostedService>().OfType<RegistrationEmailWorker>().Single();
        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        await sender.Received(1).SendConfirmationLinkAsync(user, email,
            Arg.Is<string>(link => link.StartsWith("https://identity.example/accounts/confirm?") && link.Contains("userId=user1") && link.Contains("code=")));
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("")]
    public async Task Queued_Resend_Should_Log_A_Warning_When_Stored_Email_Is_Empty(string? storedEmail)
    {
        const string email = "caller@example.com";
        using var userManager = CreateUserManager();
        var confirmationService = Substitute.For<IIdentityConfirmationService>();
        var user = new SampleUser { Id = "u1" };
        userManager.FindByEmailAsync(email).Returns(user);
        userManager.GetEmailAsync(user).Returns(storedEmail);
        var logger = Substitute.For<ILogger>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);
        var loggerFactory = Substitute.For<ILoggerFactory>();
        loggerFactory.CreateLogger(Arg.Any<string>()).Returns(logger);
        var services = new ServiceCollection().AddSingleton(userManager).AddSingleton(confirmationService).AddSingleton(loggerFactory);
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();

        var http = new DefaultHttpContext { RequestServices = provider };
        var endpoint = new ApiEndpoint(typeof(SampleIdentityRegisterController), nameof(SampleIdentityRegisterController.ConfirmEmail));
        IdentityEmailDelivery.QueueRegistrationInstructions<SampleUser>(http, email, endpoint).Should().Be(IdentityEmailAdmission.Acknowledged);
        provider.GetRequiredService<RegistrationEmailQueue>().Requests.Complete();
        var worker = provider.GetServices<IHostedService>().OfType<RegistrationEmailWorker>().Single();
        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        var warnings = logger.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(ILogger.Log) &&
            Equals(call.GetArguments()[0], LogLevel.Warning));
        warnings.Should().ContainSingle().Which.GetArguments()[2]!.ToString().Should()
            .Be("Confirmation email resend skipped because the account has no stored email address.");
        await confirmationService.DidNotReceiveWithAnyArgs().SendConfirmationEmailAsync<SampleUser>(
            null!, null!, null!, null!, null!, default);
    }

    [Theory]
    [DataInlineUnit(null, "valid")]
    [DataInlineUnit("", "valid")]
    [DataInlineUnit(" ", "valid")]
    [DataInlineUnit("user-1", null)]
    [DataInlineUnit("user-1", "")]
    [DataInlineUnit("user-1", " ")]
    public async Task ConfirmEmail_Should_Reject_Missing_Or_Blank_Query_Values_Without_Looking_Up_User(
        DrnTestContextUnit services, string? userId, string? code)
    {
        using var users = CreateUserManager();
        services.ServiceCollection.AddSingleton(CreateSignInManager(users));
        services.ServiceCollection.AddSingleton(Substitute.For<IUserStore<SampleUser>>());
        services.ServiceCollection.AddSingleton(Substitute.For<IIdentityConfirmationService>());
        ScopeContext.InitializeForTest(services);
        var controller = new BaseRegisterProbeController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.ApplyConfirmation(userId!, code!, null);

        result.Should().BeOfType<UnauthorizedHttpResult>();
        await users.DidNotReceive().FindByIdAsync(Arg.Any<string>());
    }

    [Theory]
    [DataInlineUnit(false, false, "email_confirmation_failed")]
    [DataInlineUnit(false, true, "email_change_failed")]
    [DataInlineUnit(true, true, "email_changed")]
    public async Task ConfirmEmail_Should_Audit_Failures_Without_Raw_UserId_And_Audit_EmailChanged_On_Success(
        DrnTestContextUnit services, bool succeeds, bool isEmailChange, string expectedReason)
    {
        using var users = CreateUserManager();
        services.ServiceCollection.AddSingleton(CreateSignInManager(users));
        var store = Substitute.For<IStagedIdentityStore<SampleUser>>();
        services.ServiceCollection.AddSingleton<IUserStore<SampleUser>>(store);
        services.ServiceCollection.AddSingleton(Substitute.For<IIdentityConfirmationService>());
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u-confirm" };
        users.GetUserIdAsync(user).Returns(user.Id);
        if (succeeds)
        {
            users.FindByIdAsync(user.Id).Returns(user);
            users.IsEmailConfirmedAsync(user).Returns(true);
            users.ChangeEmailAsync(user, "updated@example.com", "raw-token").Returns(IdentityResult.Success);
        }
        else
        {
            users.FindByIdAsync("untrusted-raw-id").Returns((SampleUser?)null);
        }

        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var http = new DefaultHttpContext { RequestServices = services };
        if (isEmailChange)
            http.Request.QueryString = new QueryString("?changedEmail=updated%40example.com");
        http.Features.Set<IScopedLog>(log);
        var controller = new BaseRegisterProbeController { ControllerContext = new ControllerContext { HttpContext = http } };
        var encodedCode = IdentityApiHelper.EncodeToken("raw-token");

        var result = await controller.ApplyConfirmation(succeeds ? user.Id : "untrusted-raw-id", encodedCode,
            isEmailChange ? "updated@example.com" : null);

        if (succeeds)
        {
            result.Should().BeOfType<ContentHttpResult>().Which.ResponseContent.Should().Be("Thank you for confirming your email.");
            log.EventId.Should().Be(HostingLogEvents.IdentityRevocation.Id);
            log.EventOutcome.Should().Be("completed");
            log.EventReason.Should().Be(expectedReason);
            log.GetLogs()["IdentityAuditUserId"].Should().Be(user.Id);
            await store.Received(1).SetUserNameAsync(user, "updated@example.com", Arg.Any<CancellationToken>());
            store.DidNotReceive().DiscardChanges(user);
            await users.DidNotReceiveWithAnyArgs().SetUserNameAsync(default!, default!);
        }
        else
        {
            result.Should().BeOfType<UnauthorizedHttpResult>();
            log.EventId.Should().Be(HostingLogEvents.IdentityRecovery.Id);
            log.EventOutcome.Should().Be("failed");
            log.EventReason.Should().Be(expectedReason);
            System.Text.Json.JsonSerializer.Serialize(log.GetLogs()).Should().NotContain("untrusted-raw-id");
        }
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Uncommitted_Email_Change_Should_Discard_The_Staged_Name(DrnTestContextUnit services, bool canceled)
    {
        var store = Substitute.For<IStagedIdentityStore<SampleUser>>();
        using var users = CreateUserManagerWithStore(store);
        services.ServiceCollection.AddSingleton<IUserStore<SampleUser>>(store);
        services.ServiceCollection.AddSingleton(CreateSignInManager(users));
        var user = new SampleUser { Id = "u1" };
        users.FindByIdAsync(user.Id).Returns(user);
        users.IsEmailConfirmedAsync(user).Returns(true);
        const string address = "updated@example.com";
        var change = canceled
            ? Task.FromCanceled<IdentityResult>(new CancellationToken(true))
            : Task.FromResult(IdentityResult.Failed(users.ErrorDescriber.InvalidToken()));
        users.ChangeEmailAsync(user, address, "token").Returns(change);
        var controller = new BaseRegisterProbeController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var apply = () => controller.ApplyConfirmation(user.Id, IdentityApiHelper.EncodeToken("token"), address);
        if (canceled) await apply.Should().ThrowAsync<OperationCanceledException>();
        else (await apply()).Should().BeOfType<UnauthorizedHttpResult>();
        await store.Received(1).SetUserNameAsync(user, address, Arg.Any<CancellationToken>());
        store.Received(1).DiscardChanges(user);
    }

    [Theory]
    [DataInlineUnit("application/json")]
    [DataInlineUnit("text/html")]
    public async Task ConfirmEmail_Should_Return_Plain_Text_Without_Razor_When_No_Browser_Response_Is_Configured(string accept)
    {
        using var users = CreateUserManager();
        var services = new ServiceCollection();
        services.AddSingleton(CreateSignInManager(users));
        services.AddSingleton(users);
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        services.AddSingleton(sender);
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });

        var user = new SampleUser { Id = "u-confirm" };
        users.FindByIdAsync(user.Id).Returns(user);
        users.IsEmailConfirmedAsync(user).Returns(false, true);
        users.GetEmailAsync(user).Returns("owner@example.test");
        users.FindByEmailAsync("owner@example.test").Returns(user);
        users.GeneratePasswordResetTokenAsync(user).Returns("setup-token");
        users.ConfirmEmailAsync(user, "raw-token").Returns(IdentityResult.Success);
        var http = new DefaultHttpContext { RequestServices = provider };
        http.Request.Headers.Accept = accept;
        var controller = new BaseRegisterProbeController { ControllerContext = new ControllerContext { HttpContext = http } };
        var code = IdentityApiHelper.EncodeToken("raw-token");

        var queue = provider.GetRequiredService<RegistrationEmailQueue>();
        for (var i = 0; i < 5; i++)
            queue.ReserveCaller(new DefaultHttpContext());
        IdentityEmailDelivery.QueuePasswordResetCode<SampleUser>(http, "owner@example.test", out var suppressed)
            .Should().Be(IdentityEmailAdmission.Acknowledged);
        suppressed.Should().BeTrue();

        var result = await controller.ApplyConfirmation(user.Id, code, null);

        result.Should().BeOfType<ContentHttpResult>().Which.ResponseContent.Should().Be("Thank you for confirming your email.");
        queue.Requests.CanEnqueue.Should().BeTrue();
        (await controller.ApplyConfirmation(user.Id, code, null)).Should().BeOfType<UnauthorizedHttpResult>();
        await users.Received(1).ConfirmEmailAsync(user, "raw-token");
        await users.Received(1).GetEmailAsync(user);
        queue.Requests.Complete();
        await queue.Requests.RunAsync((request, _) => request.DeliverAsync(http), Timeout.InfiniteTimeSpan);
        await sender.Received(1).SendPasswordResetCodeAsync(user, "owner@example.test", Arg.Any<string>());
        await sender.ReceivedWithAnyArgs(1).SendPasswordResetCodeAsync(default!, default!, default!);
    }

    [Theory]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, true)]
    [DataInlineUnit(true, false)]
    public async Task ConfirmEmail_Should_Preserve_The_Outcome_When_The_Result_View_Throws(
        DrnTestContextUnit services, bool razorPage, bool confirmed)
    {
        using var users = CreateUserManager();
        var pageUtils = Substitute.For<IPageUtils>();
        pageUtils.RenderPageAsync(Arg.Any<string>(), Arg.Any<Action<ConfirmationResultModel>>(), Arg.Any<HttpContext>())
            .Returns(Task.FromException<string>(new InvalidOperationException("View rendering unavailable.")));
        services.ServiceCollection.AddSingleton(CreateSignInManager(users));
        services.ServiceCollection.AddSingleton(Substitute.For<IUserStore<SampleUser>>());
        services.ServiceCollection.AddSingleton(Substitute.For<IIdentityConfirmationService>());
        services.ServiceCollection.AddSingleton(pageUtils);
        services.ServiceCollection.AddSingleton(Substitute.For<IEmailSender<SampleUser>>());
        services.ServiceCollection.Configure<DrnPageOptions>(options => options.Confirmation.ResultPage = "/User/ConfirmationResult");
        services.ServiceCollection.AddTransient<IdentityConfirmationViews>();
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u-confirm" };
        users.FindByIdAsync(user.Id).Returns(user);
        users.ConfirmEmailAsync(user, "raw-token").Returns(confirmed ? IdentityResult.Success : IdentityResult.Failed());

        var http = new DefaultHttpContext { RequestServices = services };
        var log = Substitute.For<IScopedLog>();
        http.Features.Set(log);
        http.Request.Headers.Accept = "text/html";
        var encodedCode = IdentityApiHelper.EncodeToken("raw-token");

        if (razorPage)
        {
            var page = new ConfirmationPageProbe { PageContext = new PageContext { HttpContext = http } };
            page.ModelState.SetModelValue("code", encodedCode, encodedCode);
            page.ModelState.MarkFieldValid("code");
            var result = await page.OnPostAsync(user.Id, encodedCode, null);
            var text = result.Should().BeOfType<ContentResult>().Which;
            text.StatusCode.Should().Be(confirmed ? StatusCodes.Status200OK : StatusCodes.Status401Unauthorized);
            text.ContentType.Should().Be("text/plain; charset=utf-8");
            text.Content.Should().Be(confirmed ? "Thank you for confirming your email." : "This link could not confirm your email.");
            page.ModelState.Count.Should().Be(0);
        }
        else
        {
            var controller = new BaseRegisterProbeController { ControllerContext = new ControllerContext { HttpContext = http } };
            var result = await controller.ApplyConfirmation(user.Id, encodedCode, null);
            result.Should().BeOfType<ContentHttpResult>().Which.ResponseContent.Should().Be("Thank you for confirming your email.");
        }
        log.Received(1).WithEvent(new ScopeEvent(HostingLogEvents.IdentityRecovery, "failed", "confirmation_view_failed"));
        await users.Received(1).ConfirmEmailAsync(user, "raw-token");
        await pageUtils.Received(1).RenderPageAsync("/Pages/User/ConfirmationResult.cshtml",
            Arg.Any<Action<ConfirmationResultModel>>(), http);
    }

    private sealed class ConfirmationPageProbe : ConfirmEmailPageModel<SampleUser>;

    private sealed class BaseRegisterProbeController : IdentityRegisterControllerBase<SampleUser>
    {
        [Sensitive(false, Justification = "Email confirmation endpoint descriptor.")]
        public override ApiEndpoint EmailEndpoint => global::Sample.Hosted.Helpers.Get.Endpoint.User.Identity.RegisterController.ConfirmEmail;
    }
}
