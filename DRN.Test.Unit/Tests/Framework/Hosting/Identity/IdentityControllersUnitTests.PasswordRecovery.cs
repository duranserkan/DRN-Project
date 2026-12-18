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
    [Fact]
    public void Password_Links_Should_Reject_Altered_Expired_And_Cross_User_Type_Tickets()
    {
        var services = new ServiceCollection();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        using var provider = services.BuildServiceProvider();
        const string email = "owner@example.test";
        const string code = "reset-code-probe";
        var ticket = PasswordResetLink.CreateTicket<SampleUser>(provider, email, code);
        var link = PasswordResetLink.ReadTicket<SampleUser>(provider, ticket);
        link.Should().NotBeNull();
        link!.Email.Should().Be(email);
        link.Code.Should().Be(code);
        PasswordResetLink.ReadTicket<IdentityUser>(provider, ticket).Should().BeNull();
        PasswordResetLink.ReadTicket<SampleUser>(provider, ticket[1..]).Should().BeNull();
        PasswordResetLink.ReadTicket<SampleUser>(provider, "malformed!").Should().BeNull();

        provider.GetRequiredService<IOptions<DataProtectionTokenProviderOptions>>().Value.TokenLifespan = TimeSpan.FromMinutes(-1);
        var expired = PasswordResetLink.CreateTicket<SampleUser>(provider, email, code);
        PasswordResetLink.ReadTicket<SampleUser>(provider, expired).Should().BeNull();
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
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Rejected_Reset_Should_Only_Identify_A_Stored_Account(bool found)
    {
        const string submittedEmail = "submitted@example.test";
        using var users = CreateUserManager();
        var user = new SampleUser { Id = "stored-id" };
        users.FindByEmailAsync(submittedEmail).Returns(found ? user : null);
        users.IsEmailConfirmedAsync(user).Returns(false);
        users.GetUserIdAsync(user).Returns(user.Id);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var http = new DefaultHttpContext();
        http.Features.Set<IScopedLog>(log);

        var result = await IdentityPasswordRecovery.ResetAsync(users, submittedEmail, "reset-probe", "password-probe", http);

        result.Errors.Should().ContainSingle().Which.Code.Should().Be(nameof(IdentityErrorDescriber.InvalidToken));
        log.EventReason.Should().Be("password_reset_failed");
        if (found)
            log.GetLogs()["IdentityAuditUserId"].Should().Be(user.Id);
        else
            log.GetLogs().Should().NotContainKey("IdentityAuditUserId");
        log.ToString().Should().NotContain(submittedEmail).And.NotContain("reset-probe").And.NotContain("password-probe");
        await users.Received(1).FindByEmailAsync(submittedEmail);
        await users.DidNotReceiveWithAnyArgs().ResetPasswordAsync(default!, default!, default!);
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
        await userManager.Received(1).IsEmailConfirmedAsync(user);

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

    [Fact]
    public void Standalone_Principal_Audit_Should_Honor_The_Stores_Native_Subject_Mapping()
    {
        var options = new IdentityOptions();
        options.ClaimsIdentity.UserIdClaimType = "uid";
        using var users = CreateUserManager(options);
        var manager = CreateSignInManager(users);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("uid", "account-42")], "test"));
        users.GetUserId(principal).Returns("account-42");
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var http = new DefaultHttpContext();
        http.Features.Set<IScopedLog>(log);

        manager.LogIdentityEvent(principal, HostingLogEvents.IdentityRevocation, "completed", "sign_out", httpContext: http);

        log.GetLogs()["IdentityAuditUserId"].Should().Be("account-42");
    }

    [Fact]
    public void Principal_Lookup_Failure_Should_Warn_Without_Using_Raw_Claims()
    {
        using var users = CreateUserManager();
        var manager = CreateSignInManager(users);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "private-claim")], "test"));
        users.GetUserId(principal).Returns(_ => throw new InvalidOperationException("private-claim"));
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var http = new DefaultHttpContext();
        http.Features.Set<IScopedLog>(log);

        manager.LogIdentityEvent(principal, HostingLogEvents.IdentityRevocation, "completed", "sign_out", httpContext: http);

        log.EventReason.Should().Be("sign_out");
        log.HasWarning.Should().BeTrue();
        log.GetLogs()["IdentityAuditCaptureUnavailable"].Should().Be(true);
        log.GetLogs().Should().NotContainKey("IdentityAuditUserId");
        System.Text.Json.JsonSerializer.Serialize(log.GetLogs()).Should().NotContain("private-claim");
    }

    [Fact]
    public async Task Password_Reset_Should_Distinguish_Malformed_Input_From_A_Store_Error()
    {
        using var users = CreateUserManager();
        const string email = "owner@example.test";
        var user = new SampleUser { Email = email };
        users.FindByEmailAsync(email).Returns(user);
        users.IsEmailConfirmedAsync(user).Returns(true);

        var invalid = await IdentityPasswordRecovery.ResetAsync(users, email, "!", "NewPass!123");
        invalid.Errors.Should().ContainSingle().Which.Code.Should().Be(nameof(IdentityErrorDescriber.InvalidToken));
        await users.DidNotReceiveWithAnyArgs().ResetPasswordAsync(default!, default!, default!);

        users.ResetPasswordAsync(user, "token", "NewPass!123").Returns(Task.FromException<IdentityResult>(new FormatException()));
        var reset = () => IdentityPasswordRecovery.ResetAsync(users, email, IdentityApiHelper.EncodeToken("token"), "NewPass!123");
        await reset.Should().ThrowAsync<FormatException>();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Password_Reset_Should_Keep_Its_Result_When_The_Audit_Logger_Throws(bool failOnEnabled)
    {
        using var users = CreateUserManager();
        var logger = new FailingAuditLogger(failOnEnabled);
        users.Logger = logger;
        var user = new SampleUser { Id = "user-1", Email = "owner@example.test" };
        users.FindByEmailAsync(user.Email).Returns(user);
        users.IsEmailConfirmedAsync(user).Returns(true);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.ResetPasswordAsync(user, "token", "NewPass!123").Returns(IdentityResult.Success);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var http = new DefaultHttpContext();
        http.Features.Set<IScopedLog>(log);

        var encoded = IdentityApiHelper.EncodeToken("token");
        var result = await IdentityPasswordRecovery.ResetAsync(users, user.Email, encoded, "NewPass!123", http);

        result.Succeeded.Should().BeTrue();
        log.EventReason.Should().Be("password_reset_completed");
        log.HasWarning.Should().BeTrue();
        log.GetLogs()["IdentityAuditCaptureUnavailable"].Should().Be(true);
        logger.Attempts.Should().Be(1);
    }

    private sealed class FailingAuditLogger(bool failOnEnabled) : ILogger
    {
        public int Attempts { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel)
        {
            Attempts++;
            return failOnEnabled ? throw new InvalidOperationException() : true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => throw new InvalidOperationException();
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
        var encoded = IdentityApiHelper.EncodeToken("raw-reset-token");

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
}
