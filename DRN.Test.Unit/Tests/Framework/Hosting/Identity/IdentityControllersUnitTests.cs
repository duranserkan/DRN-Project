using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Identity.Services;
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
        admins.CreateRegistrationAsync(Arg.Any<SampleUser>(), Arg.Any<string>()).Returns(IdentityResult.Success);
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
        if (mfaEnforced)
        {
            userManager.FindByEmailAsync("user@example.com").Returns(user);
            userManager.GetTwoFactorEnabledAsync(user).Returns(true);
            signInManager.PasswordSignInAsync(user, "Password!1", true, true).Returns(IdentitySignInResult.TwoFactorRequired);
        }
        else
        {
            signInManager.PasswordSignInAsync("user@example.com", "Password!1", true, true).Returns(IdentitySignInResult.TwoFactorRequired);
        }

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

    private static void AssertValidationProblem400Metadata(Type controllerType, string methodName)
    {
        var method = controllerType.GetMethod(methodName);
        method.Should().NotBeNull();
        method!.GetCustomAttributes<ProducesResponseTypeAttribute>().Should().Contain(attr =>
            attr.StatusCode == StatusCodes.Status400BadRequest && attr.Type == typeof(ValidationProblemDetails));
    }


    private sealed class BaseRegisterProbeController : IdentityRegisterControllerBase<SampleUser>
    {
        [Sensitive(false, Justification = "Email confirmation endpoint descriptor.")]
        public override ApiEndpoint EmailEndpoint => global::Sample.Hosted.Helpers.Get.Endpoint.User.Identity.RegisterController.ConfirmEmail;
    }
}
