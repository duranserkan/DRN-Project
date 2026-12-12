using System.Text;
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
using Microsoft.AspNetCore.WebUtilities;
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

public class IdentityControllersUnitTests
{
    [Theory]
    [DataInlineUnit("Alias <user@example.test>")]
    [DataInlineUnit("user @example.test")]
    public async Task PostInfo_Should_Reject_Invalid_New_Email_Before_Changing_Account_Or_Sending(DrnTestContextUnit services, string address)
    {
        using var users = CreateUserManager();
        var user = new SampleUser();
        users.GetUserAsync(Arg.Any<ClaimsPrincipal>()).Returns(user);
        services.ServiceCollection.AddSingleton(CreateSignInManager(users));
        var confirmation = Substitute.For<IIdentityConfirmationService>();
        services.ServiceCollection.AddSingleton(confirmation);
        ScopeContext.InitializeForTest(services);
        var controller = new SampleIdentityManagementController
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } } };

        var result = await controller.PostInfo(new InfoRequest { NewEmail = address, OldPassword = "old", NewPassword = "new" });

        result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey("InvalidEmail");
        await users.DidNotReceiveWithAnyArgs().ChangePasswordAsync(default!, default!, default!);
        confirmation.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public void Password_Recovery_Should_Allow_Anonymous_Access_Only_On_Recovery_Actions()
    {
        typeof(IdentityPasswordControllerBase<>).GetCustomAttribute<ApiControllerAttribute>().Should().NotBeNull();
        typeof(SampleIdentityPasswordController).GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
        typeof(SampleIdentityPasswordController).GetMethod(nameof(SampleIdentityPasswordController.Reset))!
            .GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull();
        typeof(SampleIdentityPasswordController).GetMethod(nameof(SampleIdentityPasswordController.Forgot))!
            .GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull();

        AssertValidationProblem400Metadata(typeof(IdentityPasswordControllerBase<>), nameof(IdentityPasswordControllerBase<SampleUser>.Reset));
        AssertValidationProblem400Metadata(typeof(IdentityPasswordControllerBase<>), nameof(IdentityPasswordControllerBase<SampleUser>.Forgot));
        AssertValidationProblem400Metadata(typeof(IdentityRegisterControllerBase<>), nameof(IdentityRegisterControllerBase<SampleUser>.ResendConfirmationEmail));
    }

    [Theory]
    [DataInlineUnit("stored@example.com")]
    [DataInlineUnit((string?)null)]
    public async Task Register_Should_Use_Only_The_Persisted_Recipient(DrnTestContextUnit services, string? storedEmail)
    {
        using var users = CreateUserManager();
        var store = Substitute.For<IUserEmailStore<SampleUser>>();
        var confirmation = Substitute.For<IIdentityConfirmationService>();
        services.ServiceCollection.AddSingleton(CreateSignInManager(users));
        services.ServiceCollection.AddSingleton<IUserStore<SampleUser>>(store);
        services.ServiceCollection.AddSingleton(confirmation);
        var queue = new RegistrationEmailQueue();
        services.ServiceCollection.AddSingleton(queue);
        ScopeContext.InitializeForTest(services);
        users.SupportsUserEmail.Returns(true);
        var admins = Substitute.For<IUserAdminRepository>();
        admins.CreateRegistrationAsync(Arg.Any<SampleUser>()).Returns(IdentityResult.Success);
        users.GetEmailAsync(Arg.Any<SampleUser>()).Returns(storedEmail);
        var initialAdmin = new InitialAdminRegistration(new IdentityConfig(), admins, users, Substitute.For<IEmailSender<SampleUser>>());
        var controller = new SampleIdentityRegisterController(initialAdmin)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Register(new RegisterRequest { Email = "input@example.com", Password = "Password!1" });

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

        users.CreateAsync(Arg.Any<SampleUser>(), Arg.Any<string>()).Returns(IdentityResult.Success);
        var baseController = new BaseRegisterProbeController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };
        var baseResult = await baseController.Register(new RegisterRequest { Email = "input@example.com", Password = "Password!1" });
        if (storedEmail == null)
        {
            baseResult.Should().BeOfType<ValidationProblem>();
            await confirmation.DidNotReceiveWithAnyArgs().SendConfirmationEmailAsync<SampleUser>(default!, default!, default!, default!, default!);
        }
        else
        {
            baseResult.Should().BeOfType<Ok>();
            await confirmation.Received(1).SendConfirmationEmailAsync(Arg.Any<SampleUser>(), users, baseController.HttpContext,
                baseController.EmailEndpoint, storedEmail);
        }
    }

    [Theory]
    [DataInlineUnit]
    public async Task Register_Should_Validate_Password_Before_Handling_Reserved_Initial_Admin_Email(DrnTestContextUnit services)
    {
        var identityOptions = new IdentityOptions();
        IdentitySettings.ApplyDefaults(identityOptions);
        using var users = CreateUserManager(identityOptions, new PasswordValidator<SampleUser>());
        var store = Substitute.For<IUserEmailStore<SampleUser>>();
        var confirmation = Substitute.For<IIdentityConfirmationService>();
        var admins = Substitute.For<IUserAdminRepository>();
        admins.IsInitialSetupCompleteAsync().Returns(false);
        services.ServiceCollection.AddSingleton<RegistrationEmailQueue>();
        services.ServiceCollection.AddSingleton(CreateSignInManager(users));
        services.ServiceCollection.AddSingleton<IUserStore<SampleUser>>(store);
        services.ServiceCollection.AddSingleton(confirmation);
        ScopeContext.InitializeForTest(services);
        const string email = "admin@example.test";
        var initialAdmin = new InitialAdminRegistration(new IdentityConfig { InitialSystemAdminEmail = email }, admins, users,
            Substitute.For<IEmailSender<SampleUser>>());
        var controller = new SampleIdentityRegisterController(initialAdmin)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Register(new RegisterRequest { Email = email, Password = "x" });

        result.Should().BeOfType<ValidationProblem>();
        await admins.DidNotReceiveWithAnyArgs().GetOrCreateInitialUserAsync(default!);
        await confirmation.DidNotReceiveWithAnyArgs().SendConfirmationEmailAsync<SampleUser>(default!, default!, default!, default!, default!);
    }

    [Theory]
    [DataInlineUnit(null, "code")]
    [DataInlineUnit("", "code")]
    [DataInlineUnit("not-an-email", "code")]
    [DataInlineUnit("user@example.test", null)]
    [DataInlineUnit("user@example.test", "")]
    public async Task Missing_Recovery_Input_Should_Return_InvalidToken_Before_Account_Lookup(string? email, string? code)
    {
        var attribute = new IdentityEmailAddressAttribute();
        attribute.FormatErrorMessage("Email").Should().Be("Enter a valid email address.");
        var store = Substitute.For<IUserEmailStore<SampleUser>>();
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<SampleUser>>(store);
        services.AddIdentityCore<SampleUser>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();

        var result = await IdentityPasswordRecovery.ResetAsync(users, email, code, "NewPassword!42");
        result.Errors.Should().ContainSingle().Which.Code.Should().Be(nameof(IdentityErrorDescriber.InvalidToken));
        await store.DidNotReceiveWithAnyArgs().FindByEmailAsync(default!, default);
    }

    [Theory]
    [DataInlineUnit(null, false)]
    [DataInlineUnit("stored@example.com", false)]
    [DataInlineUnit("stored@example.com", true)]
    public async Task Password_Recovery_SendCode_Should_Not_Require_ScopeContext_On_Missing_Email_Or_Sender_Failure(
        string? storedEmail, bool hasRequestLog)
    {
        using var users = CreateUserManager();
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var user = new SampleUser { Id = "u1", Email = storedEmail, EmailConfirmed = true };
        users.FindByEmailAsync("caller@example.com").Returns(user);
        users.IsEmailConfirmedAsync(user).Returns(true);
        users.GetEmailAsync(user).Returns(storedEmail);
        users.GeneratePasswordResetTokenAsync(user).Returns("reset-token");
        sender.SendPasswordResetCodeAsync(user, Arg.Any<string>(), Arg.Any<string>())
            .Returns(_ => Task.FromException(new InvalidOperationException("Relay unavailable")));
        ScopeContext.Log.Should().BeNull();
        var http = new DefaultHttpContext();
        var log = hasRequestLog ? Substitute.For<IScopedLog>() : null;
        if (log != null) http.Features.Set(log);

        var send = () => IdentityPasswordRecovery.SendCodeAsync(http, users, sender, "caller@example.com");

        await send.Should().NotThrowAsync();
        log?.Received(1).AddWarning(Arg.Is<string>(message => message.Contains("delivery failed")));
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Queued_Recovery_Should_Record_The_Smtp_Stage_Or_Log_A_Fallback_Warning(bool hasScopedLog)
    {
        const string email = "recipient@example.test";
        var user = new SampleUser { Email = email, EmailConfirmed = true };
        using var users = CreateUserManager();
        users.FindByEmailAsync(email).Returns(user);
        users.IsEmailConfirmedAsync(user).Returns(true);
        users.GetEmailAsync(user).Returns(email);
        users.GeneratePasswordResetTokenAsync(user).Returns("test-token");
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        sender.SendPasswordResetCodeAsync(user, email, Arg.Any<string>()).Returns(Task.FromException(new InvalidOperationException(email)));
        var logger = Substitute.For<ILogger>();
        var loggerFactory = Substitute.For<ILoggerFactory>();
        loggerFactory.CreateLogger(Arg.Any<string>()).Returns(logger);
        var services = new ServiceCollection().AddSingleton(users).AddSingleton(sender).AddSingleton(loggerFactory);
        var scopedLog = Substitute.For<IScopedLog>();
        if (hasScopedLog) services.AddScoped<IScopedLog>(_ => scopedLog);
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        IdentityEmailDelivery.QueuePasswordResetCode<SampleUser>(http, email).Should().Be(IdentityEmailAdmission.Acknowledged);
        provider.GetRequiredService<RegistrationEmailQueue>().Requests.Complete();

        var worker = provider.GetServices<IHostedService>().OfType<RegistrationEmailWorker>().Single();
        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        const string expectedWarning = "Password reset email delivery failed during Send.";
        if (hasScopedLog)
        {
            scopedLog.Received(1).Add("SmtpDeliveryStage", nameof(SmtpDeliveryStage.Send));
            scopedLog.Received(1).AddWarning(expectedWarning);
            return;
        }
        var warnings = logger.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(ILogger.Log) &&
            Equals(call.GetArguments()[0], LogLevel.Warning));
        var arguments = warnings.Should().ContainSingle().Which.GetArguments();
        arguments[2]!.ToString().Should().Be(expectedWarning);
        arguments[3].Should().BeNull();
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
    [DataInlineUnit(false, null)]
    [DataInlineUnit(true, null)]
    [DataInlineUnit(true, "stage")]
    [DataInlineUnit(true, "warning")]
    public async Task Direct_Recovery_Should_Attempt_Stored_Email_Delivery(DrnTestContextUnit services, bool deliveryFails, string? failingDiagnostic)
    {
        using var userManager = CreateUserManager();
        var emailSender = Substitute.For<IEmailSender<SampleUser>>();
        services.ServiceCollection.AddSingleton(userManager);
        services.ServiceCollection.AddSingleton(emailSender);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "stored@example.com" };
        userManager.FindByEmailAsync("CALLER@EXAMPLE.COM").Returns(user);
        userManager.FindByEmailAsync("unknown@example.com").Returns((SampleUser?)null);
        userManager.IsEmailConfirmedAsync(user).Returns(true);
        userManager.GetEmailAsync(user).Returns("stored@example.com");
        userManager.GeneratePasswordResetTokenAsync(user).Returns("reset-token");

        var http = new DefaultHttpContext { RequestServices = services };

        if (deliveryFails)
            emailSender.SendPasswordResetCodeAsync(user, "stored@example.com", Arg.Any<string>())
                .Returns(Task.FromException(new SmtpDeliveryException(SmtpDeliveryStage.Send)));
        if (failingDiagnostic != null)
        {
            var sink = Substitute.For<IScopedLog>();
            if (failingDiagnostic == "stage")
                sink.When(x => x.Add("SmtpDeliveryStage", nameof(SmtpDeliveryStage.Send))).Do(_ => throw new InvalidOperationException());
            else
                sink.When(x => x.AddWarning(Arg.Any<string>(), null)).Do(_ => throw new InvalidOperationException());
            http.Features.Set(sink);
        }

        await IdentityPasswordRecovery.SendCodeAsync(http, userManager, emailSender, "CALLER@EXAMPLE.COM");
        await IdentityPasswordRecovery.SendCodeAsync(http, userManager, emailSender, "unknown@example.com");

        if (http.Features.Get<IScopedLog>() is { } requestLog)
        {
            requestLog.Received(1).Add("SmtpDeliveryStage", nameof(SmtpDeliveryStage.Send));
            requestLog.Received(1).AddWarning("Password reset email delivery failed during Send.");
        }
        else
        {
            ScopeContext.Log.HasWarning.Should().Be(deliveryFails);
            var logs = ScopeContext.Log.GetLogs();
            if (deliveryFails) logs["SmtpDeliveryStage"].Should().Be(nameof(SmtpDeliveryStage.Send));
            else logs.Should().NotContainKey("SmtpDeliveryStage");
        }
        await emailSender.Received(1).SendPasswordResetCodeAsync(user, "stored@example.com", Arg.Any<string>());
        await emailSender.DidNotReceive().SendPasswordResetCodeAsync(user, "CALLER@EXAMPLE.COM", Arg.Any<string>());
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("")]
    public async Task Direct_Recovery_Should_Warn_When_Confirmed_User_Has_No_Stored_Email(
        DrnTestContextUnit services, string? storedEmail)
    {
        using var userManager = CreateUserManager();
        var emailSender = Substitute.For<IEmailSender<SampleUser>>();
        services.ServiceCollection.AddSingleton(userManager);
        services.ServiceCollection.AddSingleton(emailSender);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1" };
        userManager.FindByEmailAsync("caller@example.com").Returns(user);
        userManager.IsEmailConfirmedAsync(user).Returns(true);
        userManager.GetEmailAsync(user).Returns(storedEmail);

        await IdentityPasswordRecovery.SendCodeAsync(new DefaultHttpContext { RequestServices = services }, userManager, emailSender, "caller@example.com");
        ScopeContext.Log.HasWarning.Should().BeTrue();
        await emailSender.DidNotReceiveWithAnyArgs().SendPasswordResetCodeAsync(default!, default!, default!);
    }

    [Theory]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(false, true)]
    public async Task Login_Should_Only_Remember_Client_When_Mfa_Is_Not_Enforced(
        DrnTestContextUnit services, bool mfaEnforced, bool expectedRememberClient)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var authOptions = new AuthorizationOptions
        {
            DefaultPolicy = mfaEnforced
                ? new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
                : new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()
        };
        var bearerMonitor = Substitute.For<IOptionsMonitor<BearerTokenOptions>>();
        bearerMonitor.Get(Arg.Any<string>()).Returns(new BearerTokenOptions());

        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(TimeProvider.System);
        services.ServiceCollection.AddSingleton(bearerMonitor);
        services.ServiceCollection.AddSingleton(Options.Create(authOptions));
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        if (mfaEnforced)
        {
            userManager.GetTwoFactorEnabledAsync(user).Returns(true);
            userManager.GetValidTwoFactorProvidersAsync(user).Returns(["Authenticator"]);
        }
        signInManager.PasswordSignInAsync(user, "Password!1", true, true).Returns(IdentitySignInResult.TwoFactorRequired);

        signInManager.TwoFactorAuthenticatorSignInAsync("123456", true, Arg.Any<bool>())
            .Returns(IdentitySignInResult.Success);

        var controller = new SampleIdentityLoginController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Login(new LoginRequest
        {
            Email = "user@example.com",
            Password = "Password!1",
            TwoFactorCode = "123456"
        }, useCookies: true, useSessionCookies: false);

        result.Should().BeOfType<EmptyHttpResult>();
        await signInManager.Received(1).TwoFactorAuthenticatorSignInAsync("123456", true, expectedRememberClient);
    }

    [Theory]
    [DataInlineUnit(false, false)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(true, true)]
    public async Task Refresh_Should_Challenge_When_The_Account_Or_Original_Ticket_Is_Ineligible(
        DrnTestContextUnit services, bool canSignIn, bool rejectingValidatorFirst)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var protector = new TicketDataFormat(new EphemeralDataProtectionProvider().CreateProtector("refresh-test"));
        var bearerMonitor = Substitute.For<IOptionsMonitor<BearerTokenOptions>>();
        bearerMonitor.Get(Arg.Any<string>()).Returns(new BearerTokenOptions { RefreshTokenProtector = protector });
        var validator = Substitute.For<IConfirmedEmailTicketValidator<SampleUser>>();
        var accepting = Substitute.For<IConfirmedEmailTicketValidator<SampleUser>>();
        accepting.IsCurrentAsync(Arg.Any<SampleUser>(), Arg.Any<ClaimsPrincipal>()).Returns(true);
        services.ServiceCollection.AddSingleton(rejectingValidatorFirst ? validator : accepting);
        services.ServiceCollection.AddSingleton(rejectingValidatorFirst ? accepting : validator);
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(TimeProvider.System);
        services.ServiceCollection.AddSingleton(bearerMonitor);
        services.ServiceCollection.AddSingleton(Options.Create(new AuthorizationOptions()));
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1" };
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id)], IdentityConstants.BearerScheme));
        signInManager.ValidateSecurityStampAsync(Arg.Any<ClaimsPrincipal?>()).Returns(user);
        signInManager.CanSignInAsync(user).Returns(canSignIn);
        validator.IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>()).Returns(false);
        var refreshToken = protector.Protect(new AuthenticationTicket(principal,
            new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) }, $"{IdentityConstants.BearerScheme}:RefreshToken"));
        var controller = new SampleIdentityLoginController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Refresh(new RefreshRequest { RefreshToken = refreshToken });

        result.Should().BeOfType<ChallengeHttpResult>();
        await signInManager.Received(1).CanSignInAsync(user);
        await validator.Received(canSignIn ? 1 : 0).IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>());
        await accepting.Received(canSignIn && !rejectingValidatorFirst ? 1 : 0).IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>());
        await signInManager.DidNotReceive().CreateUserPrincipalAsync(Arg.Any<SampleUser>());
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

        var result = await controller.ConfirmEmail(userId!, code!, null);

        result.Should().BeOfType<UnauthorizedHttpResult>();
        await users.DidNotReceive().FindByIdAsync(Arg.Any<string>());
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task TwoFactorAuth_Should_Disable_Clear_Codes_And_Reset_Key_Through_UserManager(
        DrnTestContextUnit services, bool resetSharedKey)
    {
        using var users = CreateUserManager();
        var (controller, user, signInManager) = CreateMfaController(services, users);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        controller.HttpContext.Features.Set<IScopedLog>(log);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.GetTwoFactorEnabledAsync(user).Returns(true, false);
        users.SetTwoFactorEnabledAsync(user, false).Returns(IdentityResult.Success);
        users.SupportsUserTwoFactorRecoveryCodes.Returns(true);
        users.GenerateNewTwoFactorRecoveryCodesAsync(user, 0).Returns([]);
        users.ResetAuthenticatorKeyAsync(user).Returns(IdentityResult.Success);
        users.GetAuthenticatorKeyAsync(user).Returns("NEWKEY123456");

        var request = resetSharedKey ? new TwoFactorRequest { ResetSharedKey = true } : new TwoFactorRequest { Enable = false };
        var result = await controller.TwoFactorAuth(request);

        var response = result.Should().BeOfType<Ok<TwoFactorResponse>>().Which.Value!;
        response.IsTwoFactorEnabled.Should().BeFalse();
        response.SharedKey.Should().Be("NEWKEY123456");
        response.RecoveryCodesLeft.Should().Be(0);
        Received.InOrder(() =>
        {
            _ = users.ResetAuthenticatorKeyAsync(user);
            _ = users.GenerateNewTwoFactorRecoveryCodesAsync(user, 0);
            _ = users.SetTwoFactorEnabledAsync(user, false);
        });
        log.EventId.Should().Be(HostingLogEvents.IdentityFactorChanged.Id);
        log.EventOutcome.Should().Be(resetSharedKey ? "reset" : "disabled");
        log.EventReason.Should().Be(resetSharedKey ? "shared_key_reset" : "authenticator_disabled");
        await signInManager.DidNotReceive().SignOutAsync();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task TwoFactorAuth_Should_Reject_Recovery_Reset_When_Disabled_And_Keep_2Fa_Enabled_When_Key_Reset_Fails(
        DrnTestContextUnit services, bool rejectRecoveryReset)
    {
        using var users = CreateUserManager();
        var (controller, user, signInManager) = CreateMfaController(services, users);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        controller.HttpContext.Features.Set<IScopedLog>(log);
        users.GetTwoFactorEnabledAsync(user).Returns(true);
        users.SupportsUserTwoFactorRecoveryCodes.Returns(true);
        users.ResetAuthenticatorKeyAsync(user).Returns(IdentityResult.Failed(new IdentityError { Code = "ConcurrencyFailure", Description = "Conflict" }));

        var result = await controller.TwoFactorAuth(new TwoFactorRequest { Enable = false, ResetRecoveryCodes = rejectRecoveryReset });

        var problem = result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails;
        problem.Errors.Should().ContainKey(rejectRecoveryReset ? "RequiresEnrollment" : "ConcurrencyFailure");
        await users.DidNotReceive().SetTwoFactorEnabledAsync(Arg.Any<SampleUser>(), Arg.Any<bool>());
        await users.DidNotReceive().GenerateNewTwoFactorRecoveryCodesAsync(Arg.Any<SampleUser>(), Arg.Any<int>());
        await users.Received(rejectRecoveryReset ? 0 : 1).ResetAuthenticatorKeyAsync(user);
        await users.DidNotReceive().GetAuthenticatorKeyAsync(user);
        await signInManager.DidNotReceive().SignOutAsync();
        log.Event.Should().BeNull();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task TwoFactorAuth_Disable_Should_Stage_Store_Mutations_Atomically_When_Store_Is_Registered_And_Fail_Closed_Otherwise(
        DrnTestContextUnit services, bool hasStoreInDi)
    {
        using var users = CreateUserManager();
        if (hasStoreInDi)
        {
            var store = Substitute.For<IUserAuthenticatorKeyStore<SampleUser>, IUserTwoFactorRecoveryCodeStore<SampleUser>>();
            services.ServiceCollection.AddSingleton<IUserStore<SampleUser>>(store);
            var (controller, user, signInManager) = CreateMfaController(services, users);
            users.GetTwoFactorEnabledAsync(user).Returns(true);
            users.GenerateNewAuthenticatorKey().Returns("STAGEDKEY123");
            users.SetTwoFactorEnabledAsync(user, false).Returns(IdentityResult.Failed(new IdentityError { Code = "DisableFailed", Description = "Failed." }));

            var result = await controller.TwoFactorAuth(new TwoFactorRequest { Enable = false });

            result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey("DisableFailed");
            Received.InOrder(() =>
            {
                _ = store.SetAuthenticatorKeyAsync(user, "STAGEDKEY123", Arg.Any<CancellationToken>());
                _ = ((IUserTwoFactorRecoveryCodeStore<SampleUser>)store).ReplaceCodesAsync(user, Arg.Is<IEnumerable<string>>(c => !c.Any()), Arg.Any<CancellationToken>());
                _ = users.SetTwoFactorEnabledAsync(user, false);
            });
            await users.DidNotReceive().ResetAuthenticatorKeyAsync(user);
            await signInManager.DidNotReceive().SignOutAsync();
            return;
        }

        var (fallbackController, fallbackUser, fallbackSignInManager) = CreateMfaController(services, users);
        users.GetTwoFactorEnabledAsync(fallbackUser).Returns(true);
        users.SupportsUserTwoFactorRecoveryCodes.Returns(true);
        users.ResetAuthenticatorKeyAsync(fallbackUser).Returns(IdentityResult.Success);
        users.GenerateNewTwoFactorRecoveryCodesAsync(fallbackUser, 0).Returns((IEnumerable<string>?)null);

        var fallbackResult = await fallbackController.TwoFactorAuth(new TwoFactorRequest { Enable = false });

        fallbackResult.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey("RecoveryCodeClearFailed");
        await users.Received(1).ResetAuthenticatorKeyAsync(fallbackUser);
        await users.Received(1).GenerateNewTwoFactorRecoveryCodesAsync(fallbackUser, 0);
        await users.DidNotReceive().SetTwoFactorEnabledAsync(Arg.Any<SampleUser>(), Arg.Any<bool>());
        await fallbackSignInManager.DidNotReceive().SignOutAsync();
    }

    [Theory]
    [DataInlineUnit(true, true, true, false, true)]
    [DataInlineUnit(true, false, true, false, false)]
    [DataInlineUnit(true, true, false, false, false)]
    [DataInlineUnit(false, false, true, false, false)]
    [DataInlineUnit(true, true, true, true, false)]
    public async Task TwoFactorAuth_Disable_Should_Sign_Out_Only_For_Matching_Cookie_Without_Bearer_Auth(
        DrnTestContextUnit services, bool hasCookieSession, bool matchingCookieUser, bool wasEnabled,
        bool bearerSucceededWithAppType, bool expectedSignOut)
    {
        using var users = CreateUserManager();
        var authService = Substitute.For<IAuthenticationService>();
        var schemes = Substitute.For<IAuthenticationSchemeProvider>();
        schemes.GetSchemeAsync(IdentityConstants.BearerScheme).Returns(new AuthenticationScheme(IdentityConstants.BearerScheme, null, typeof(StubAuthHandler)));
        schemes.GetSchemeAsync(IdentityConstants.ApplicationScheme).Returns(new AuthenticationScheme(IdentityConstants.ApplicationScheme, null, typeof(StubAuthHandler)));
        services.ServiceCollection.AddSingleton(authService);
        services.ServiceCollection.AddSingleton(schemes);
        var usesApplicationIdentity = hasCookieSession || bearerSucceededWithAppType;
        var authenticationType = usesApplicationIdentity ? IdentityConstants.ApplicationScheme : IdentityConstants.BearerScheme;
        var (controller, user, signInManager) = CreateMfaController(services, users, authenticationType);
        var http = controller.HttpContext;
        authService.AuthenticateAsync(http, IdentityConstants.BearerScheme).Returns(bearerSucceededWithAppType
            ? AuthenticateResult.Success(new AuthenticationTicket(http.User, IdentityConstants.BearerScheme))
            : AuthenticateResult.NoResult());
        var cookieSubject = matchingCookieUser ? user.Id : "other-user";
        var cookiePrincipal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, cookieSubject)], IdentityConstants.ApplicationScheme));
        authService.AuthenticateAsync(http, IdentityConstants.ApplicationScheme).Returns(hasCookieSession
            ? AuthenticateResult.Success(new AuthenticationTicket(cookiePrincipal, IdentityConstants.ApplicationScheme))
            : AuthenticateResult.NoResult());
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        http.Features.Set<IScopedLog>(log);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.GetUserId(cookiePrincipal).Returns(cookieSubject);
        users.GetTwoFactorEnabledAsync(user).Returns(wasEnabled, false);
        users.SetTwoFactorEnabledAsync(user, false).Returns(IdentityResult.Success);
        users.SupportsUserTwoFactorRecoveryCodes.Returns(true);
        users.GenerateNewTwoFactorRecoveryCodesAsync(user, 0).Returns([]);
        users.ResetAuthenticatorKeyAsync(user).Returns(IdentityResult.Success);
        users.GetAuthenticatorKeyAsync(user).Returns("NEWKEY123456");

        var result = await controller.TwoFactorAuth(new TwoFactorRequest { ResetSharedKey = true });

        result.Should().BeOfType<Ok<TwoFactorResponse>>();
        await signInManager.Received(expectedSignOut ? 1 : 0).SignOutAsync();
        await authService.Received(wasEnabled && !bearerSucceededWithAppType ? 1 : 0)
            .AuthenticateAsync(http, IdentityConstants.ApplicationScheme);
        log.EventId.Should().Be(HostingLogEvents.IdentityFactorChanged.Id);
        log.EventOutcome.Should().Be("reset");
        if (expectedSignOut)
        {
            ((List<object>)log.GetLogs()["AdditionalEvents"]).Should().Equal(
                new ScopeEvent(HostingLogEvents.IdentityRevocation, "forced", "two_factor_disabled_sign_out"));
        }
        else
        {
            log.GetLogs().Should().NotContainKey("AdditionalEvents");
        }
    }

    [Theory]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(true, true)]
    [DataInlineUnit(false, false)]
    public async Task TwoFactorAuth_When_GenerateRecoveryCodes_Returns_Null_Or_Empty_Should_Audit_Failure_And_Reject_ResetRecoveryCodes(
        DrnTestContextUnit services, bool resetRecoveryCodes, bool emptyInsteadOfNull)
    {
        using var users = CreateUserManager();
        var (controller, user, _) = CreateMfaController(services, users);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        controller.HttpContext.Features.Set<IScopedLog>(log);
        users.GetUserIdAsync(user).Returns(user.Id);
        IEnumerable<string>? generated = emptyInsteadOfNull ? [] : null;
        users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10).Returns(generated);

        if (resetRecoveryCodes)
        {
            users.GetTwoFactorEnabledAsync(user).Returns(true);

            var result = await controller.TwoFactorAuth(new TwoFactorRequest { ResetRecoveryCodes = true });

            result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors
                .Should().ContainKey("RecoveryCodeGenerationFailed");
            log.EventId.Should().Be(HostingLogEvents.IdentityRecovery.Id);
            log.EventOutcome.Should().Be("failed");
            log.EventReason.Should().Be("recovery_codes_generation_failed");
            log.GetLogs()["IdentityAuditUserId"].Should().Be(user.Id);
            return;
        }

        users.GetTwoFactorEnabledAsync(user).Returns(false, true);
        users.VerifyTwoFactorTokenAsync(user, Arg.Any<string>(), "123456").Returns(true);
        users.SetTwoFactorEnabledAsync(user, true).Returns(IdentityResult.Success);
        users.CountRecoveryCodesAsync(user).Returns(0);

        var enableResult = await controller.TwoFactorAuth(new TwoFactorRequest { Enable = true, TwoFactorCode = "123456" });

        var response = enableResult.Should().BeOfType<Ok<TwoFactorResponse>>().Which.Value!;
        response.IsTwoFactorEnabled.Should().BeTrue();
        response.RecoveryCodes.Should().BeNull();
        log.EventId.Should().Be(HostingLogEvents.IdentityFactorChanged.Id);
        log.EventOutcome.Should().Be("enabled");
        log.EventReason.Should().Be("authenticator_enabled");
        ((List<object>)log.GetLogs()["AdditionalEvents"]).Should().Equal(
            new ScopeEvent(HostingLogEvents.IdentityRecovery, "failed", "recovery_codes_generation_failed"));
    }

    [Theory]
    [DataInlineUnit]
    public async Task TwoFactorAuth_When_Already_Enabled_Should_Skip_Duplicate_SetTwoFactorEnabled_And_Audit(DrnTestContextUnit services)
    {
        using var users = CreateUserManager();
        var (controller, user, _) = CreateMfaController(services, users);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        controller.HttpContext.Features.Set<IScopedLog>(log);
        users.GetTwoFactorEnabledAsync(user).Returns(true);
        users.VerifyTwoFactorTokenAsync(user, Arg.Any<string>(), "123456").Returns(true);
        users.CountRecoveryCodesAsync(user).Returns(5);

        var result = await controller.TwoFactorAuth(new TwoFactorRequest { Enable = true, TwoFactorCode = "123456" });

        var response = result.Should().BeOfType<Ok<TwoFactorResponse>>().Which.Value!;
        response.IsTwoFactorEnabled.Should().BeTrue();
        response.RecoveryCodesLeft.Should().Be(5);
        await users.DidNotReceive().SetTwoFactorEnabledAsync(Arg.Any<SampleUser>(), Arg.Any<bool>());
        log.Event.Should().BeNull();
    }

    [Theory]
    [DataInlineUnit]
    public async Task Login_Should_Fall_Back_To_FindByNameAsync_When_Email_Lookup_Returns_Null(DrnTestContextUnit services)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var bearerMonitor = Substitute.For<IOptionsMonitor<BearerTokenOptions>>();
        bearerMonitor.Get(Arg.Any<string>()).Returns(new BearerTokenOptions());
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(TimeProvider.System);
        services.ServiceCollection.AddSingleton(bearerMonitor);
        services.ServiceCollection.AddSingleton(Options.Create(new AuthorizationOptions()));
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", UserName = "alice-handle", Email = "alice@example.com" };
        userManager.FindByEmailAsync("alice-handle").Returns((SampleUser?)null);
        userManager.FindByNameAsync("alice-handle").Returns(user);
        signInManager.PasswordSignInAsync(user, "Password!1", false, true).Returns(IdentitySignInResult.Success);

        var controller = new SampleIdentityLoginController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Login(new LoginRequest { Email = "alice-handle", Password = "Password!1" },
            useCookies: false, useSessionCookies: false);

        result.Should().BeOfType<EmptyHttpResult>();
        await userManager.Received(1).FindByEmailAsync("alice-handle");
        await userManager.Received(1).FindByNameAsync("alice-handle");
        await signInManager.Received(1).PasswordSignInAsync(user, "Password!1", false, true);
    }

    [Theory]
    [DataInlineUnit("missing")]
    [DataInlineUnit("oversized")]
    [DataInlineUnit("failed-authenticator")]
    [DataInlineUnit("locked-out-recovery")]
    public async Task Login_Should_Sign_Out_Pending_TwoFactor_Cookie_When_Second_Factor_Fails_Or_Is_Missing(
        DrnTestContextUnit services, string scenario)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var authService = Substitute.For<IAuthenticationService>();
        var bearerMonitor = Substitute.For<IOptionsMonitor<BearerTokenOptions>>();
        bearerMonitor.Get(Arg.Any<string>()).Returns(new BearerTokenOptions());
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(authService);
        services.ServiceCollection.AddSingleton(TimeProvider.System);
        services.ServiceCollection.AddSingleton(bearerMonitor);
        services.ServiceCollection.AddSingleton(Options.Create(new AuthorizationOptions()));
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        userManager.GetUserIdAsync(user).Returns(user.Id);
        signInManager.PasswordSignInAsync(user, "Password!1", false, true).Returns(IdentitySignInResult.TwoFactorRequired);
        signInManager.TwoFactorAuthenticatorSignInAsync("000000", false, false).Returns(IdentitySignInResult.Failed);
        signInManager.TwoFactorRecoveryCodeSignInAsync("BAD-CODE").Returns(IdentitySignInResult.LockedOut);

        var http = new DefaultHttpContext { RequestServices = services };
        var controller = new SampleIdentityLoginController { ControllerContext = new ControllerContext { HttpContext = http } };
        var request = scenario switch
        {
            "missing" => new LoginRequest { Email = "user@example.com", Password = "Password!1" },
            "oversized" => new LoginRequest { Email = "user@example.com", Password = "Password!1", TwoFactorRecoveryCode = new string('R', 65) },
            "failed-authenticator" => new LoginRequest { Email = "user@example.com", Password = "Password!1", TwoFactorCode = "000000" },
            _ => new LoginRequest { Email = "user@example.com", Password = "Password!1", TwoFactorRecoveryCode = "BAD-CODE" }
        };

        var result = await controller.Login(request, useCookies: false, useSessionCookies: false);

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        await authService.Received(1).SignOutAsync(http, IdentityConstants.TwoFactorUserIdScheme, null);
    }

    [Theory]
    [DataInlineUnit]
    public async Task Login_Refresh_And_PostInfo_Should_Return_ValidationProblem_When_ModelState_Is_Invalid(DrnTestContextUnit services)
    {
        using var users = CreateUserManager();
        var (management, _, _) = CreateMfaController(services, users);
        var login = new SampleIdentityLoginController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        login.ModelState.AddModelError("Email", "Required");
        (await login.Login(new LoginRequest { Email = "", Password = "" }, false, false)).Should().BeOfType<ValidationProblem>();
        (await login.Refresh(new RefreshRequest { RefreshToken = "" })).Should().BeOfType<ValidationProblem>();

        management.ModelState.AddModelError("NewEmail", "Invalid");
        (await management.PostInfo(new InfoRequest())).Should().BeOfType<ValidationProblem>();
        await users.DidNotReceive().GetUserAsync(Arg.Any<ClaimsPrincipal>());
    }

    [Theory]
    [DataInlineUnit]
    public async Task PostInfo_Should_Audit_EmailChangeRequested_When_Sending_Confirmation(DrnTestContextUnit services)
    {
        using var users = CreateUserManager();
        services.ServiceCollection.AddSingleton(new InitialAdminRegistration(
            new IdentityConfig(), Substitute.For<IUserAdminRepository>(), users, Substitute.For<IEmailSender<SampleUser>>()));
        var (controller, user, _) = CreateMfaController(services, users);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        controller.HttpContext.Features.Set<IScopedLog>(log);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.GetEmailAsync(user).Returns("old@example.com");
        users.IsEmailConfirmedAsync(user).Returns(true);

        var result = await controller.PostInfo(new InfoRequest { NewEmail = "new@example.com" });

        result.Should().BeOfType<Ok<InfoResponse>>();
        log.EventId.Should().Be(HostingLogEvents.IdentityRevocation.Id);
        log.EventOutcome.Should().Be("initiated");
        log.EventReason.Should().Be("email_change_requested");
        log.GetLogs()["IdentityAuditUserId"].Should().Be(user.Id);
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
        services.ServiceCollection.AddSingleton(Substitute.For<IUserStore<SampleUser>>());
        services.ServiceCollection.AddSingleton(Substitute.For<IIdentityConfirmationService>());
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u-confirm" };
        users.GetUserIdAsync(user).Returns(user.Id);
        if (succeeds)
        {
            users.FindByIdAsync(user.Id).Returns(user);
            users.ChangeEmailAsync(user, "updated@example.com", "raw-token").Returns(IdentityResult.Success);
            users.SetUserNameAsync(user, "updated@example.com").Returns(IdentityResult.Success);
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
        var encodedCode = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes("raw-token"));

        var result = await controller.ConfirmEmail(succeeds ? user.Id : "untrusted-raw-id", encodedCode,
            isEmailChange ? "updated@example.com" : null);

        if (succeeds)
        {
            result.Should().BeOfType<ContentHttpResult>().Which.ResponseContent.Should().Be("Thank you for confirming your email.");
            log.EventId.Should().Be(HostingLogEvents.IdentityRevocation.Id);
            log.EventOutcome.Should().Be("completed");
            log.EventReason.Should().Be(expectedReason);
            log.GetLogs()["IdentityAuditUserId"].Should().Be(user.Id);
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
    [DataInlineUnit("application/json")]
    [DataInlineUnit("text/html")]
    public async Task ConfirmEmail_Should_Return_Plain_Text_Without_Razor_When_No_Browser_Response_Is_Configured(string accept)
    {
        using var users = CreateUserManager();
        var services = new ServiceCollection();
        services.AddSingleton(CreateSignInManager(users));
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });

        var user = new SampleUser { Id = "u-confirm" };
        users.FindByIdAsync(user.Id).Returns(user);
        users.ConfirmEmailAsync(user, "raw-token").Returns(IdentityResult.Success);
        var http = new DefaultHttpContext { RequestServices = provider };
        http.Request.Headers.Accept = accept;
        var controller = new BaseRegisterProbeController { ControllerContext = new ControllerContext { HttpContext = http } };
        var code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes("raw-token"));

        var result = await controller.ConfirmEmail(user.Id, code, null);

        result.Should().BeOfType<ContentHttpResult>().Which.ResponseContent.Should().Be("Thank you for confirming your email.");
        await users.Received(1).ConfirmEmailAsync(user, "raw-token");
    }

    [Theory]
    [DataInlineUnit]
    public async Task ConfirmEmail_Should_Fall_Back_To_Plain_Text_When_Confirmation_View_Throws_After_Commit(DrnTestContextUnit services)
    {
        using var users = CreateUserManager();
        var pageUtils = Substitute.For<IPageUtils>();
        pageUtils.RenderPageAsync(Arg.Any<string>(), Arg.Any<Action<ConfirmationResultModel>>(), Arg.Any<HttpContext>())
            .Returns(Task.FromException<string>(new InvalidOperationException("View rendering unavailable.")));
        services.ServiceCollection.AddSingleton(CreateSignInManager(users));
        services.ServiceCollection.AddSingleton(Substitute.For<IUserStore<SampleUser>>());
        services.ServiceCollection.AddSingleton(Substitute.For<IIdentityConfirmationService>());
        services.ServiceCollection.AddSingleton(pageUtils);
        services.ServiceCollection.AddSingleton(Options.Create(new IdentityConfirmationOptions { ResultPage = "/User/ConfirmationResult" }));
        services.ServiceCollection.AddTransient<IdentityConfirmationViews>();
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u-confirm" };
        users.FindByIdAsync(user.Id).Returns(user);
        users.ConfirmEmailAsync(user, "raw-token").Returns(IdentityResult.Success);

        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Headers.Accept = "text/html";
        var controller = new BaseRegisterProbeController { ControllerContext = new ControllerContext { HttpContext = http } };
        var encodedCode = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes("raw-token"));

        var result = await controller.ConfirmEmail(user.Id, encodedCode, null);

        result.Should().BeOfType<ContentHttpResult>().Which.ResponseContent.Should().Be("Thank you for confirming your email.");
        await pageUtils.Received(1).RenderPageAsync("/Pages/User/ConfirmationResult.cshtml",
            Arg.Any<Action<ConfirmationResultModel>>(), http);
    }

    [Theory]
    [DataInlineUnit(65, true)]
    [DataInlineUnit(64, false)]
    public async Task Login_Should_Reject_Oversized_TwoFactorRecoveryCode_Before_Redemption(
        DrnTestContextUnit services, int codeLength, bool rejectedBeforeRedemption)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var authOptions = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
        };
        var bearerMonitor = Substitute.For<IOptionsMonitor<BearerTokenOptions>>();
        bearerMonitor.Get(Arg.Any<string>()).Returns(new BearerTokenOptions());
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(TimeProvider.System);
        services.ServiceCollection.AddSingleton(bearerMonitor);
        services.ServiceCollection.AddSingleton(Options.Create(authOptions));
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        userManager.GetUserIdAsync(user).Returns(user.Id);
        userManager.GetTwoFactorEnabledAsync(user).Returns(true);
        userManager.GetValidTwoFactorProvidersAsync(user).Returns(["Authenticator"]);
        signInManager.PasswordSignInAsync(user, "Password!1", true, true).Returns(IdentitySignInResult.TwoFactorRequired);
        signInManager.TwoFactorRecoveryCodeSignInAsync(Arg.Any<string>()).Returns(IdentitySignInResult.Success);

        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var http = new DefaultHttpContext { RequestServices = services };
        http.Features.Set<IScopedLog>(log);
        var controller = new SampleIdentityLoginController { ControllerContext = new ControllerContext { HttpContext = http } };

        var recoveryCode = new string('A', codeLength);
        var result = await controller.Login(new LoginRequest
        {
            Email = "user@example.com",
            Password = "Password!1",
            TwoFactorRecoveryCode = recoveryCode
        }, useCookies: true, useSessionCookies: false);

        if (rejectedBeforeRedemption)
        {
            result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
            await signInManager.DidNotReceiveWithAnyArgs().TwoFactorRecoveryCodeSignInAsync(default!);
            log.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
            log.EventOutcome.Should().Be("failed");
            log.EventReason.Should().Be("invalid_credentials");
            var logs = log.GetLogs();
            logs["IdentitySignInFailureStage"].Should().Be("RecoveryCode");
            logs["IdentityAuditUserId"].Should().Be(user.Id);
        }
        else
        {
            result.Should().BeOfType<EmptyHttpResult>();
            await signInManager.Received(1).TwoFactorRecoveryCodeSignInAsync(recoveryCode);
        }
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Login_With_NonDrn_SignInManager_Under_Enforced_Mfa_Should_Block_Bypass(
        DrnTestContextUnit services, bool rememberedClient)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var authOptions = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
        };
        var bearerMonitor = Substitute.For<IOptionsMonitor<BearerTokenOptions>>();
        bearerMonitor.Get(Arg.Any<string>()).Returns(new BearerTokenOptions());
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(TimeProvider.System);
        services.ServiceCollection.AddSingleton(bearerMonitor);
        services.ServiceCollection.AddSingleton(Options.Create(authOptions));
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        userManager.GetTwoFactorEnabledAsync(user).Returns(true);
        userManager.GetValidTwoFactorProvidersAsync(user).Returns(rememberedClient ? ["Authenticator"] : []);
        signInManager.IsTwoFactorClientRememberedAsync(user).Returns(rememberedClient);

        var controller = new SampleIdentityLoginController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Login(new LoginRequest { Email = "user@example.com", Password = "Password!1" },
            useCookies: true, useSessionCookies: false);

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        await signInManager.Received(rememberedClient ? 1 : 0).ForgetTwoFactorClientAsync();
        await signInManager.DidNotReceiveWithAnyArgs().PasswordSignInAsync(default(SampleUser)!, default!, default, default);
    }

    [Theory]
    [DataInlineUnit(true, true)]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(false, false)]
    public async Task Login_Under_Enforced_Mfa_When_PasswordSignIn_Bypasses_TwoFactor_Should_Never_Issue_Or_SignOut_Bearer(
        DrnTestContextUnit services, bool useCookies, bool applicationSchemeRegistered)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var authService = Substitute.For<IAuthenticationService>();
        var schemes = Substitute.For<IAuthenticationSchemeProvider>();
        schemes.GetSchemeAsync(IdentityConstants.ApplicationScheme).Returns(applicationSchemeRegistered
            ? new AuthenticationScheme(IdentityConstants.ApplicationScheme, null, typeof(StubAuthHandler))
            : (AuthenticationScheme?)null);
        var authOptions = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
        };
        var bearerMonitor = Substitute.For<IOptionsMonitor<BearerTokenOptions>>();
        bearerMonitor.Get(Arg.Any<string>()).Returns(new BearerTokenOptions());
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(authService);
        services.ServiceCollection.AddSingleton(schemes);
        services.ServiceCollection.AddSingleton(TimeProvider.System);
        services.ServiceCollection.AddSingleton(bearerMonitor);
        services.ServiceCollection.AddSingleton(Options.Create(authOptions));
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        userManager.GetUserIdAsync(user).Returns(user.Id);
        userManager.GetTwoFactorEnabledAsync(user).Returns(true);
        userManager.GetValidTwoFactorProvidersAsync(user).Returns(["Authenticator"]);
        signInManager.IsTwoFactorClientRememberedAsync(user).Returns(false);

        string? schemeDuringPasswordSignIn = null;
        signInManager.PasswordSignInAsync(user, "Password!1", Arg.Any<bool>(), true).Returns(_ =>
        {
            schemeDuringPasswordSignIn = signInManager.AuthenticationScheme;
            return IdentitySignInResult.Success;
        });

        var http = new DefaultHttpContext { RequestServices = services };
        var controller = new SampleIdentityLoginController { ControllerContext = new ControllerContext { HttpContext = http } };

        var result = await controller.Login(new LoginRequest { Email = "user@example.com", Password = "Password!1" },
            useCookies: useCookies, useSessionCookies: false);

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        schemeDuringPasswordSignIn.Should().Be(IdentityConstants.ApplicationScheme);
        await authService.DidNotReceive().SignOutAsync(http, IdentityConstants.BearerScheme, Arg.Any<AuthenticationProperties?>());
        await authService.Received(applicationSchemeRegistered ? 1 : 0)
            .SignOutAsync(http, IdentityConstants.ApplicationScheme, null);
    }

    [Theory]
    [DataInlineUnit]
    public async Task Login_Bearer_Under_Enforced_Mfa_Should_Select_Bearer_Scheme_Only_After_TwoFactor_Challenge(DrnTestContextUnit services)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var authOptions = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
        };
        var bearerMonitor = Substitute.For<IOptionsMonitor<BearerTokenOptions>>();
        bearerMonitor.Get(Arg.Any<string>()).Returns(new BearerTokenOptions());
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(TimeProvider.System);
        services.ServiceCollection.AddSingleton(bearerMonitor);
        services.ServiceCollection.AddSingleton(Options.Create(authOptions));
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        userManager.GetTwoFactorEnabledAsync(user).Returns(true);
        userManager.GetValidTwoFactorProvidersAsync(user).Returns(["Authenticator"]);
        signInManager.IsTwoFactorClientRememberedAsync(user).Returns(false);

        string? schemeDuringPasswordSignIn = null;
        string? schemeDuringTwoFactorSignIn = null;
        signInManager.PasswordSignInAsync(user, "Password!1", false, true).Returns(_ =>
        {
            schemeDuringPasswordSignIn = signInManager.AuthenticationScheme;
            return IdentitySignInResult.TwoFactorRequired;
        });
        signInManager.TwoFactorAuthenticatorSignInAsync("123456", false, false).Returns(_ =>
        {
            schemeDuringTwoFactorSignIn = signInManager.AuthenticationScheme;
            return IdentitySignInResult.Success;
        });

        var controller = new SampleIdentityLoginController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await controller.Login(new LoginRequest
        {
            Email = "user@example.com",
            Password = "Password!1",
            TwoFactorCode = "123456"
        }, useCookies: false, useSessionCookies: false);

        result.Should().BeOfType<EmptyHttpResult>();
        schemeDuringPasswordSignIn.Should().Be(IdentityConstants.ApplicationScheme);
        schemeDuringTwoFactorSignIn.Should().Be(IdentityConstants.BearerScheme);
    }

    private sealed class StubAuthHandler : IAuthenticationHandler
    {
        public Task InitializeAsync(AuthenticationScheme scheme, HttpContext context) => Task.CompletedTask;
        public Task<AuthenticateResult> AuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
        public Task ChallengeAsync(AuthenticationProperties? properties) => Task.CompletedTask;
        public Task ForbidAsync(AuthenticationProperties? properties) => Task.CompletedTask;
    }

    private static (SampleIdentityManagementController Controller, SampleUser User, SignInManager<SampleUser> SignInManager)
        CreateMfaController(DrnTestContextUnit services, UserManager<SampleUser> users, string? scheme = null)
    {
        var authenticationScheme = scheme ?? IdentityConstants.BearerScheme;
        var claims = AuthenticationClaimConfig.Default;
        var authOptions = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
        };
        var user = new SampleUser { Id = "u1" };
        users.GetUserAsync(Arg.Any<ClaimsPrincipal>()).Returns(user);
        var signInManager = CreateSignInManager(users);
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(Substitute.For<IIdentityConfirmationService>());
        services.ServiceCollection.AddSingleton(Options.Create(authOptions));
        services.ServiceCollection.AddSingleton(claims);
        ScopeContext.InitializeForTest(services);

        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(claims.Subject.Type, user.Id),
                new Claim(claims.Mfa.ClaimType, claims.Mfa.ClaimValue)
            ], authenticationScheme))
        };
        var controller = new SampleIdentityManagementController { ControllerContext = new ControllerContext { HttpContext = http } };

        return (controller, user, signInManager);
    }

    private static void AssertValidationProblem400Metadata(Type controllerType, string methodName)
    {
        var method = controllerType.GetMethod(methodName);
        method.Should().NotBeNull();
        method!.GetCustomAttributes<ProducesResponseTypeAttribute>().Should().Contain(attr =>
            attr.StatusCode == StatusCodes.Status400BadRequest && attr.Type == typeof(ValidationProblemDetails));
    }


    [Theory]
    [DataInlineUnit]
    public async Task IdentityPasswordRecovery_Should_Emit_Correlated_Recovery_Audit_Events_Without_Secrets(DrnTestContextUnit services)
    {
        using var users = CreateUserManager();
        var user = new SampleUser { Id = "u-rec", Email = "secret@example.com" };
        users.FindByEmailAsync("secret@example.com").Returns(user);
        users.IsEmailConfirmedAsync(user).Returns(true);
        users.GetEmailAsync(user).Returns("secret@example.com");
        users.GetUserIdAsync(user).Returns("u-rec");
        users.GeneratePasswordResetTokenAsync(user).Returns("raw-reset-token");
        users.ResetPasswordAsync(user, "raw-reset-token", "NewPass!123").Returns(IdentityResult.Success);
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        using var settings = SettingsProvider.Development();
        var dispatchLog = new ScopedLog(settings);
        var dispatchHttp = new DefaultHttpContext { RequestServices = services };
        dispatchHttp.Features.Set<IScopedLog>(dispatchLog);

        await IdentityPasswordRecovery.SendCodeAsync(dispatchHttp, users, sender, "secret@example.com");

        dispatchLog.EventId.Should().Be(HostingLogEvents.IdentityRecovery.Id);
        dispatchLog.EventOutcome.Should().Be("dispatched");
        dispatchLog.EventReason.Should().Be("password_reset_dispatched");
        var dispatchData = dispatchLog.GetLogs();
        dispatchData["IdentityAuditUserId"].Should().Be("u-rec");
        System.Text.Json.JsonSerializer.Serialize(dispatchData).Should().NotContain("secret@example.com").And.NotContain("raw-reset-token");

        var resetLog = new ScopedLog(settings);
        var resetHttp = new DefaultHttpContext { RequestServices = services };
        resetHttp.Features.Set<IScopedLog>(resetLog);
        var encoded = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes("raw-reset-token"));

        var resetResult = await IdentityPasswordRecovery.ResetAsync(users, "secret@example.com", encoded, "NewPass!123", resetHttp);

        resetResult.Succeeded.Should().BeTrue();
        resetLog.EventId.Should().Be(HostingLogEvents.IdentityRecovery.Id);
        resetLog.EventOutcome.Should().Be("completed");
        resetLog.EventReason.Should().Be("password_reset_completed");
        resetLog.GetLogs()["IdentityAuditUserId"].Should().Be("u-rec");
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task IdentityPasswordRecovery_SendCode_For_Loaded_User_Should_Verify_Confirmation_Without_Requerying_Email(
        DrnTestContextUnit services, bool emailConfirmed)
    {
        using var users = CreateUserManager();
        var user = new SampleUser { Id = "u-rec", Email = "secret@example.com", EmailConfirmed = emailConfirmed };
        users.IsEmailConfirmedAsync(user).Returns(emailConfirmed);
        users.GetEmailAsync(user).Returns("secret@example.com");
        users.GetUserIdAsync(user).Returns("u-rec");
        users.GeneratePasswordResetTokenAsync(user).Returns("raw-reset-token");
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        using var settings = SettingsProvider.Development();
        var dispatchLog = new ScopedLog(settings);
        var dispatchHttp = new DefaultHttpContext { RequestServices = services };
        dispatchHttp.Features.Set<IScopedLog>(dispatchLog);

        await IdentityPasswordRecovery.SendCodeAsync(dispatchHttp, users, sender, user);

        await users.DidNotReceiveWithAnyArgs().FindByEmailAsync(default!);
        await users.Received(1).IsEmailConfirmedAsync(user);
        if (emailConfirmed)
        {
            await sender.Received(1).SendPasswordResetCodeAsync(user, "secret@example.com", Arg.Any<string>());
            dispatchLog.EventId.Should().Be(HostingLogEvents.IdentityRecovery.Id);
            dispatchLog.EventOutcome.Should().Be("dispatched");
            dispatchLog.EventReason.Should().Be("password_reset_dispatched");
            dispatchLog.GetLogs()["IdentityAuditUserId"].Should().Be("u-rec");
        }
        else
        {
            await users.DidNotReceive().GetEmailAsync(user);
            await users.DidNotReceive().GeneratePasswordResetTokenAsync(user);
            await sender.DidNotReceiveWithAnyArgs().SendPasswordResetCodeAsync(default!, default!, default!);
            dispatchLog.Event.Should().BeNull();
        }
    }

    private sealed class BaseRegisterProbeController : IdentityRegisterControllerBase<SampleUser>
    {
        [Sensitive(false, Justification = "Email confirmation endpoint descriptor.")]
        public override ApiEndpoint EmailEndpoint => global::Sample.Hosted.Helpers.Get.Endpoint.User.Identity.RegisterController.ConfirmEmail;
    }
}
