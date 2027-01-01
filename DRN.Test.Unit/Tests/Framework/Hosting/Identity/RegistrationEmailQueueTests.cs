using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel.Attributes;
using static DRN.Framework.Testing.Providers.IdentityMailWorker;
using DRN.Framework.Utils.Logging.Diagnostics;
using DRN.Test.Unit.Tests.Framework.Utils.Logging;
using DRN.Test.Unit.Tests.Support;
using DRN.Test.Utils.Testing;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute.Extensions;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public class RegistrationEmailQueueTests
{
    private readonly record struct Recipient(string? Tenant, [property: Personal] string Email);
    private readonly record struct DeliveryKind(string? Tenant, bool IsRecovery);

    private static readonly string[] DistinctPrefixes = ["/Gateway", "/gateway"];
    private static readonly string[] CoalescedPrefix = ["/Gateway"];

    [Fact]
    public async Task Factor_Notices_Should_Require_The_Configured_Tenant_Without_Coalescing_Changes()
    {
        var queue = new RegistrationEmailQueue(Options.Create(new IdentityConfirmationOptions { ResendTenantRouteParameter = "tenant" }));
        var normalizer = Substitute.For<ILookupNormalizer>();
        await using var provider = new ServiceCollection().AddSingleton(queue).AddSingleton(normalizer).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        var log = Substitute.For<IScopedLog>();
        http.Features.Set(log);
        var capacity = queue.Requests.AvailableSlots;
        void Notify() => RegistrationEmailQueue.NotifyFactorChange<IdentityUser>(http, "42", "owner@example.test", "Authenticator enabled");

        Notify();
        http.Request.RouteValues["tenant"] = " ";
        Notify();
        log.Received(2).Add("IdentityMailSuppressionReason", "MissingTenant");
        queue.Requests.AvailableSlots.Should().Be(capacity);
        http.Request.RouteValues["tenant"] = "one";
        Notify();
        Notify();
        queue.Requests.AvailableSlots.Should().Be(capacity - 2);
        normalizer.DidNotReceive().NormalizeEmail(Arg.Any<string>());
    }

    [Fact]
    public async Task Recovery_Notices_Should_Ignore_Ordinary_Opt_In_And_Contain_Address_Lookup_Failures()
    {
        const string email = "owner@example.test";
        var user = new IdentityUser { Id = "account-42", Email = email };
        using var users = CreateSetupUsers(user);
        users.SupportsUserEmail.Returns(true);
        users.GetEmailAsync(user).Returns(Task.FromException<string?>(new InvalidOperationException(email)), Task.FromResult<string?>(email));
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        var log = Substitute.For<IScopedLog>();
        http.Features.Set(log);
        var requests = provider.GetRequiredService<RegistrationEmailQueue>().Requests;
        var capacity = requests.AvailableSlots;
        Task NotifyAsync() => RegistrationEmailQueue.NotifyFactorChangeAsync(http, users, user, "Authenticator replaced", recoveryUserId: user.Id);

        await NotifyAsync();
        log.Received(1).Add("IdentityMailFailure", "FactorNoticeLookupFailed");
        requests.AvailableSlots.Should().Be(capacity);
        await NotifyAsync();
        requests.AvailableSlots.Should().Be(capacity - 1);
        await users.DidNotReceive().GetUserIdAsync(user);
    }

    [Fact]
    public async Task Factor_Notices_Should_Require_Confirmation_And_Keep_The_Origin_On_Transport_Failure()
    {
        const string email = "owner@example.test";
        const string subject = "Authenticator enabled";
        var user = new IdentityUser { Id = "account-42", Email = email };
        using var users = CreateSetupUsers(user);
        users.SupportsUserEmail.Returns(true);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.IsEmailConfirmedAsync(user).Returns(false, true);
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        services.Configure<DrnIdentityOptions>(options => options.NotifyFactorChanges = true);
        services.AddScoped<IScopedLog>(_ => new ScopedLog(settings));
        var logger = new RecordingLogger<RegistrationEmailWorker>(LogLevel.Warning);
        AddWorkerLogger(services, logger);
        var transport = Substitute.For<IEmailSender>();
        transport.SendEmailAsync(email, subject, Arg.Any<string>()).Returns(_ => Task.FromException(new InvalidOperationException(email)));
        services.AddSingleton(transport);
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        var origin = new ScopedLog(settings);
        http.Features.Set<IScopedLog>(origin);
        var requests = provider.GetRequiredService<RegistrationEmailQueue>().Requests;
        var capacity = requests.AvailableSlots;
        await RegistrationEmailQueue.NotifyFactorChangeAsync(http, users, user, subject);
        requests.AvailableSlots.Should().Be(capacity);
        await RegistrationEmailQueue.NotifyFactorChangeAsync(http, users, user, subject);
        requests.AvailableSlots.Should().Be(capacity - 1);
        http.RequestAborted = new CancellationToken(canceled: true);
        await IdentityUnitTestSupport.RunMailWorkerAsync(provider);
        RegistrationEmailQueue.NotifyFactorChange<IdentityUser>(http, user.Id, email, subject);
        origin.GetLogs()["IdentityMailFailure"].Should().Be("FactorNoticeQueueUnavailable");

        await transport.Received(1).SendEmailAsync(email, subject, Arg.Any<string>());
        var message = logger.Messages.Should().ContainSingle().Which;
        message.Should().Contain("Two-factor security notice delivery failed during Send.").And.NotContain(email);
        var fields = JsonSerializer.Deserialize<JsonElement>(message);
        fields.GetProperty("ChangeUserId").GetString().Should().Be(user.Id);
        fields.GetProperty("OriginCorrelationId").GetString().Should().Be(origin.CorrelationId);
    }

    [Theory]
    [DataInlineUnit("account-42")]
    [DataInlineUnit("184297")]
    [DataInlineUnit("00000000-0000-0000-0000-000000000042")]
    [DataInlineUnit("-42")]
    [DataInlineUnit("12-34")]
    public void Email_Change_Capture_Should_Keep_The_Account_Id_And_Protect_The_Recipient_And_Stamp(string id)
    {
        var key = new RegistrationEmailKey(typeof(IdentityUser), new HostString("example.test"), null, "tenant-1",
            "PRIVATE@EXAMPLE.TEST", false, id) { SecurityStamp = "stamp-probe" };

        var capture = DiagnosticTestSupport.Policy().Capture("Delivery", key);

        var fields = JsonSerializer.SerializeToElement(capture.Value);
        fields.GetProperty("ChangeUserId").GetString().Should().Be(id);
        fields.GetProperty("StoreUserId").GetString().Should().Be(ScopedLogConventions.IgnoredLogValue);
        fields.GetProperty("Tenant").GetString().Should().Be("tenant-1");
        fields.GetProperty("NormalizedEmail").GetString().Should().Be(DiagnosticSanitizer.Redacted);
        fields.TryGetProperty("SecurityStamp", out _).Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("")]
    [DataInlineUnit("   ")]
    [DataInlineUnit("private-id@example.test")]
    public void Email_Change_Capture_Should_Omit_Blank_And_Email_Based_Store_Ids(string? id)
    {
        var key = new RegistrationEmailKey(typeof(IdentityUser), new HostString("example.test"), null, null,
            "PRIVATE@EXAMPLE.TEST", false, id);
        key.ChangeUserId.Should().BeNull();
        var fields = JsonSerializer.SerializeToElement(DiagnosticTestSupport.Policy().Capture("Delivery", key).Value);
        fields.GetProperty("StoreUserId").GetString().Should().Be(ScopedLogConventions.IgnoredLogValue);
        fields.GetProperty("ChangeUserId").ValueKind.Should().Be(JsonValueKind.Null);
        if (!string.IsNullOrWhiteSpace(id)) fields.GetRawText().Should().NotContain(id);
    }

    [Fact]
    public async Task Unknown_Recovery_Address_Should_Skip_Delivery_Without_A_Warning()
    {
        using var users = IdentityUnitTestSupport.CreateUserManager();
        var sender = Substitute.For<IEmailSender<IdentityUser>>();
        const string email = "unknown@example.com";
        users.FindByEmailAsync(email).Returns((IdentityUser?)null);
        var skipped = await IdentityPasswordRecovery.DeliverCodeAsync(new DefaultHttpContext(), users, sender, email);
        skipped.Delivered.Should().BeFalse();
        skipped.Warning.Should().BeNull();
        sender.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("standalone")]
    [DataInlineUnit("queued")]
    [DataInlineUnit("lookup")]
    public async Task Setup_Resend_Should_Drain_Within_The_Admitted_Slot_And_Keep_The_First_Origin(string overlap)
    {
        const string email = "owner@example.test";
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        services.AddScoped<IScopedLog>(_ => new ScopedLog(settings));
        var logger = new RecordingLogger<RegistrationEmailWorker>(LogLevel.Warning);
        AddWorkerLogger(services, logger);
        var sender = Substitute.For<IEmailSender<IdentityUser>>();
        sender.SendPasswordResetCodeAsync(Arg.Any<IdentityUser>(), email, Arg.Any<string>())
            .Returns(_ => Task.FromException(new SmtpDeliveryException(SmtpDeliveryStage.Send)));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookup = new TaskCompletionSource<IdentityUser?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var user = new IdentityUser { Email = email };
        using var users = CreateSetupUsers(user);
        users.FindByEmailAsync(email).Returns(_ =>
        {
            started.TrySetResult();
            return lookup.Task;
        });
        services.AddSingleton(users).AddSingleton(sender);
        await using var provider = services.BuildServiceProvider();
        var queue = provider.GetRequiredService<RegistrationEmailQueue>();
        var worker = GetWorker(provider);
        var http = new DefaultHttpContext { RequestServices = provider };
        var origin = new ScopedLog(settings);
        http.Features.Set<IScopedLog>(origin);
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        var capacity = queue.Requests.AvailableSlots;
        if (overlap != "standalone")
        {
            queue.TryEnqueue<IdentityUser>(http, email, endpoint).Should().BeTrue();
            http.Features.Set<IScopedLog>(new ScopedLog(settings));
        }
        if (overlap != "lookup") RequestSetup();
        var limit = TimeSpan.FromSeconds(10);
        List<IDisposable> held = [];
        await worker.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await started.Task.WaitAsync(limit, TestContext.Current.CancellationToken);
            if (overlap == "lookup") RequestSetup();
            queue.Requests.AvailableSlots.Should().Be(capacity - 1);
            while (queue.Requests.TryReserve() is { } slot) held.Add(slot);
            queue.Requests.Complete();
            lookup.SetResult(user);
            await worker.ExecuteTask!.WaitAsync(limit, TestContext.Current.CancellationToken);
        }
        finally
        {
            lookup.TrySetResult(null);
            foreach (var slot in held) slot.Dispose();
            await worker.StopAsync(CancellationToken.None);
        }

        await users.Received(1).FindByEmailAsync(Arg.Any<string>());
        await sender.Received(1).SendPasswordResetCodeAsync(user, email, Arg.Any<string>());
        queue.Requests.AvailableSlots.Should().Be(capacity);
        var message = logger.Messages.Should().ContainSingle().Which;
        message.Should().Contain("Password reset email delivery failed during Send.").And.NotContain(email);
        var fields = JsonSerializer.Deserialize<JsonElement>(message);
        fields.GetProperty("OriginCorrelationId").GetString().Should().Be(origin.CorrelationId);
        fields.GetProperty("CorrelationId").GetString().Should().NotBe(origin.CorrelationId);

        void RequestSetup() => IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, email, endpoint, out _, includeAccountSetup: true)
            .Should().Be(IdentityEmailAdmission.Acknowledged);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Setup_Resend_Should_Share_Pending_And_Recently_Delivered_Recovery(bool recoveryFirst)
    {
        const string email = "owner@example.test";
        var user = new IdentityUser { Email = email };
        using var users = CreateSetupUsers(user);
        var sender = Substitute.For<IEmailSender<IdentityUser>>();
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        services.AddSingleton(users).AddSingleton(sender);
        await using var provider = services.BuildServiceProvider();
        var queue = provider.GetRequiredService<RegistrationEmailQueue>();
        var http = new DefaultHttpContext { RequestServices = provider };
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        if (recoveryFirst) queue.TryEnqueue<IdentityUser>(http, email, null).Should().BeTrue();
        queue.TryEnqueue<IdentityUser>(http, email, endpoint, null, null, out _, includeAccountSetup: true).Should().BeTrue();
        if (!recoveryFirst) queue.TryEnqueue<IdentityUser>(http, email, null).Should().BeTrue();
        queue.Requests.Complete();
        var worker = GetWorker(provider);
        await worker.StartAsync(TestContext.Current.CancellationToken);
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        await users.Received(2).FindByEmailAsync(email);
        await sender.Received(1).SendPasswordResetCodeAsync(user, email, Arg.Any<string>());
    }

    [Fact]
    public async Task Active_Setup_Should_Coalesce_Both_Requests_And_Charge_One_Admission()
    {
        const string email = "owner@example.test";
        var user = new IdentityUser { Email = email };
        using var users = CreateSetupUsers(user);
        var sender = Substitute.For<IEmailSender<IdentityUser>>();
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sender.SendPasswordResetCodeAsync(user, email, Arg.Any<string>()).Returns(_ =>
        {
            sending.TrySetResult();
            return release.Task;
        });
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        services.AddSingleton(users).AddSingleton(sender);
        await using var provider = services.BuildServiceProvider();
        var queue = provider.GetRequiredService<RegistrationEmailQueue>();
        var worker = GetWorker(provider);
        var http = new DefaultHttpContext { RequestServices = provider };
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        var capacity = queue.Requests.AvailableSlots;
        queue.TryEnqueue<IdentityUser>(http, email, endpoint, null, null, out _, includeAccountSetup: true).Should().BeTrue();
        await worker.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await sending.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            queue.TryEnqueue<IdentityUser>(http, email.ToUpperInvariant(), null).Should().BeTrue();
            queue.TryEnqueue<IdentityUser>(http, email, endpoint).Should().BeTrue();
            queue.Requests.AvailableSlots.Should().Be(capacity - 1);
            for (var i = 1; i <= 5; i++)
            {
                queue.TryEnqueue<IdentityUser>(http, $"other-{i}@example.test", null, null, null, out var suppressed).Should().BeTrue();
                suppressed.Should().Be(i == 5);
            }
        }
        finally
        {
            release.TrySetResult();
            await worker.StopAsync(CancellationToken.None);
        }
        await sender.Received(1).SendPasswordResetCodeAsync(user, email, Arg.Any<string>());
    }

    private static UserManager<IdentityUser> CreateSetupUsers(IdentityUser user)
    {
        var users = IdentityUnitTestSupport.CreateUserManager();
        users.FindByEmailAsync(user.Email!).Returns(user);
        users.IsEmailConfirmedAsync(user).Returns(true);
        users.SupportsUserPassword.Returns(true);
        users.HasPasswordAsync(user).Returns(false);
        users.GetEmailAsync(user).Returns(user.Email);
        users.GeneratePasswordResetTokenAsync(user).Returns("token");
        return users;
    }

    [Theory]
    [DataInlineUnit(false, "none")]
    [DataInlineUnit(true, "none")]
    [DataInlineUnit(false, "lookup")]
    [DataInlineUnit(false, "disposal")]
    [DataInlineUnit(true, "disposal")]
    [DataInlineUnit(false, "diagnostics")]
    public async Task First_Confirmation_During_Recovery_Should_Send_One_Code_Despite_Lookup_Or_Diagnostic_Failures(
        bool alreadyConfirmed, string fault)
    {
        const string email = "owner@example.test";
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        var sender = Substitute.For<IEmailSender<IdentityUser>>();
        services.AddSingleton(sender);
        var scopes = 0;
        var lookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var workerLog = new RecordingLogger<RegistrationEmailWorker>(LogLevel.Warning);
        AddWorkerLogger(services, workerLog);
        if (fault is "disposal" or "diagnostics")
        {
            services.AddScoped<IScopedLog>(provider =>
            {
                if (fault == "diagnostics" || provider.GetRequiredService<IHttpContextAccessor>().HttpContext == null)
                    throw new InvalidOperationException("Diagnostics unavailable.");
                var log = Substitute.For<IScopedLog, IAsyncDisposable>();
                if (scopes == 0)
                    log.ReturnsForAll<ValueTask>(_ => ValueTask.FromException(new InvalidOperationException("Disposal failed.")));
                return log;
            });
        }
        services.AddScoped(_ =>
        {
            var first = ++scopes == 1;
            var users = IdentityUnitTestSupport.CreateUserManager();
            var user = new IdentityUser();
            users.FindByEmailAsync(email).Returns(user);
            users.IsEmailConfirmedAsync(user).Returns(_ =>
            {
                lookupStarted.TrySetResult();
                return first ? confirmation.Task : Task.FromResult(true);
            });
            users.GetEmailAsync(user).Returns(email);
            users.GeneratePasswordResetTokenAsync(user).Returns("token");
            return users;
        });
        await using var provider = services.BuildServiceProvider();
        var queue = provider.GetRequiredService<RegistrationEmailQueue>();
        var worker = GetWorker(provider);
        var capacity = queue.Requests.AvailableSlots;
        queue.TryEnqueue<IdentityUser>(new DefaultHttpContext(), email, null).Should().BeTrue();
        await worker.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await lookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            queue.TryQueueInitialPasswordCode<IdentityUser>(new DefaultHttpContext(), email).Should().BeTrue();
            queue.Requests.AvailableSlots.Should().Be(capacity - 1);
        }
        finally
        {
            queue.Requests.Complete();
            if (fault == "lookup") confirmation.SetException(new InvalidOperationException("Store unavailable."));
            else confirmation.SetResult(alreadyConfirmed);
            await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }

        scopes.Should().Be(alreadyConfirmed ? 1 : 2);
        if (fault == "lookup")
            workerLog.Messages.Should().Contain("The queued email could not be processed.");
        if (fault == "disposal")
            workerLog.Messages.Should().ContainSingle(message => message == "Queued email scope cleanup failed after processing.");
        await sender.Received(1).SendPasswordResetCodeAsync(Arg.Any<IdentityUser>(), email, Arg.Any<string>());
        queue.Requests.AvailableSlots.Should().Be(capacity);
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Initial_Password_Failure_Should_Use_Confirmation_Origin_And_Allow_Fresh_Admission(bool timeout)
    {
        const string email = "owner@example.test";
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        if (timeout) services.Configure<IdentityConfirmationOptions>(o => o.ResendDeliveryTimeout = TimeSpan.FromSeconds(1));
        var warning = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        AddWorkerLogger(services, new RecordingLogger<RegistrationEmailWorker>(LogLevel.Warning, entry => warning.TrySetResult(entry.Message)));
        var sender = Substitute.For<IEmailSender<IdentityUser>>();
        services.AddSingleton(sender);
        var stalled = new TaskCompletionSource<IdentityUser?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookups = 0;
        services.AddScoped(_ =>
        {
            var users = IdentityUnitTestSupport.CreateUserManager();
            var user = new IdentityUser();
            users.FindByEmailAsync(email).Returns(_ => Interlocked.Increment(ref lookups) switch
            {
                1 => Task.FromResult<IdentityUser?>(null),
                2 when timeout => stalled.Task,
                2 => Task.FromException<IdentityUser?>(new InvalidOperationException("Lookup failed.")),
                _ => Task.FromResult<IdentityUser?>(user)
            });
            users.IsEmailConfirmedAsync(user).Returns(true);
            users.GetEmailAsync(user).Returns(email);
            users.GeneratePasswordResetTokenAsync(user).Returns("token");
            return users;
        });
        await using var provider = services.BuildServiceProvider();
        var worker = GetWorker(provider);
        var queue = provider.GetRequiredService<RegistrationEmailQueue>();
        var http = new DefaultHttpContext();
        var log = Substitute.For<IScopedLog>();
        http.Features.Set(log);
        log.CorrelationId.Returns("forgot-origin");
        queue.TryEnqueue<IdentityUser>(http, email, null).Should().BeTrue();
        log.CorrelationId.Returns("confirmation-origin");
        queue.TryQueueInitialPasswordCode<IdentityUser>(http, email).Should().BeTrue();
        var limit = TimeSpan.FromSeconds(10);
        await worker.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var message = await warning.Task.WaitAsync(limit, TestContext.Current.CancellationToken);
            message.Should().Contain("confirmation-origin").And.NotContain("forgot-origin");
            if (timeout)
            {
                message.Should().Contain("timed out");
                queue.TryQueueInitialPasswordCode<IdentityUser>(http, email).Should().BeTrue();
            }
            queue.Requests.Complete();
            await worker.ExecuteTask!.WaitAsync(limit, TestContext.Current.CancellationToken);
            await sender.Received(timeout ? 1 : 0).SendPasswordResetCodeAsync(Arg.Any<IdentityUser>(), email, Arg.Any<string>());
        }
        finally
        {
            stalled.TrySetResult(null);
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void Initial_Password_Should_Reuse_Active_Recovery_Capacity_Only_While_Admission_Is_Open()
    {
        var queue = new RegistrationEmailQueue();
        var http = new DefaultHttpContext();
        const string email = "owner@example.test";
        queue.TryEnqueue<IdentityUser>(http, email, null).Should().BeTrue();
        List<IDisposable> held = [];
        try
        {
            while (queue.Requests.TryReserve() is { } slot) held.Add(slot);
            queue.TryQueueInitialPasswordCode<IdentityUser>(http, email).Should().BeTrue();
            queue.Requests.Complete();
            queue.TryQueueInitialPasswordCode<IdentityUser>(http, email).Should().BeFalse();
        }
        finally
        {
            foreach (var slot in held) slot.Dispose();
        }
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Canceled_Delivery_Should_Require_A_Fresh_Slot_For_Password_Setup(bool setupResend)
    {
        var queue = new RegistrationEmailQueue();
        var http = new DefaultHttpContext();
        const string email = "owner@example.test";
        var endpoint = setupResend ? new ApiEndpoint(typeof(object), "ConfirmEmail") : null;
        queue.TryEnqueue<IdentityUser>(http, email, endpoint).Should().BeTrue();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        var processed = 0;
        await queue.Requests.RunAsync((request, _) =>
        {
            if (++processed != 1) return Task.CompletedTask;
            queue.BeginDelivery(request, canceled.Token);
            List<IDisposable> held = [];
            try
            {
                while (queue.Requests.TryReserve() is { } slot) held.Add(slot);
                RequestSetup().Should().BeFalse();
            }
            finally
            {
                foreach (var slot in held) slot.Dispose();
            }
            RequestSetup().Should().BeTrue();
            request.InitialPasswordRequest.Should().BeNull();
            queue.Requests.Complete();
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan, cancellationToken: TestContext.Current.CancellationToken);
        processed.Should().Be(2);

        bool RequestSetup() => setupResend
            ? queue.TryEnqueue<IdentityUser>(http, email, endpoint, null, null, out _, includeAccountSetup: true)
            : queue.TryQueueInitialPasswordCode<IdentityUser>(http, email);
    }

    [Fact]
    public void Queue_Admission_Should_Validate_Required_Arguments_Before_Resolving_Services()
    {
        const string email = "recipient@example.test";
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        Action missingContext = () => IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(null!, email, endpoint);
        Action missingEndpoint = () => IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(new DefaultHttpContext(), email, null!);
        Action missingResetContext = () => IdentityEmailDelivery.QueuePasswordResetCode<IdentityUser>(null!, email);
        Action missingReserveContext = () => IdentityEmailDelivery.ReserveCallerAdmission(null!);
        Action missingRegistrationContext = () => IdentityEmailDelivery.ReserveRegistration(null!);

        missingContext.Should().Throw<ArgumentNullException>().WithParameterName("context");
        missingEndpoint.Should().Throw<ArgumentNullException>().WithParameterName("confirmationEndpoint");
        missingResetContext.Should().Throw<ArgumentNullException>().WithParameterName("context");
        missingReserveContext.Should().Throw<ArgumentNullException>().WithParameterName("context");
        missingRegistrationContext.Should().Throw<ArgumentNullException>().WithParameterName("context");
        IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(new DefaultHttpContext(), "not-an-email", endpoint)
            .Should().Be(IdentityEmailAdmission.InvalidEmail);
        IdentityEmailDelivery.QueuePasswordResetCode<IdentityUser>(new DefaultHttpContext(), "not-an-email").Should().Be(IdentityEmailAdmission.InvalidEmail);
    }

    [Theory]
    [DataInlineUnit(0L)]
    [DataInlineUnit(4294967295L)]
    public void Standalone_Resend_Queue_Should_Reject_Unsupported_Timeouts(long milliseconds)
    {
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        services.Configure<IdentityConfirmationOptions>(options => options.ResendDeliveryTimeout = TimeSpan.FromMilliseconds(milliseconds));
        using var provider = services.BuildServiceProvider();
        Action validate = () => _ = provider.GetRequiredService<IOptions<IdentityConfirmationOptions>>().Value;
        validate.Should().Throw<OptionsValidationException>();
    }

    [Theory]
    [DataInlineUnit((string?)null, true)]
    [DataInlineUnit("tenant", true)]
    [DataInlineUnit("", false)]
    [DataInlineUnit("   ", false)]
    [DataInlineUnit(" tenant ", false)]
    [DataInlineUnit("tenant\n", false)]
    public void Standalone_Resend_Queue_Should_Validate_Tenant_Route_Parameter(string? parameter, bool valid)
    {
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        services.Configure<IdentityConfirmationOptions>(options => options.ResendTenantRouteParameter = parameter);
        using var provider = services.BuildServiceProvider();
        Action validate = () => _ = provider.GetRequiredService<IOptions<IdentityConfirmationOptions>>().Value;
        if (valid)
            validate.Should().NotThrow();
        else
            validate.Should().Throw<OptionsValidationException>();
    }

    [Theory]
    [DataInlineUnit("tenant", "east", "west")]
    [DataInlineUnit(null, "?TENANT=east", "?TENANT=west")]
    public async Task Pending_Resends_Should_Coalesce_Within_The_Store_And_Share_One_Caller_Limit(
        string? tenantParameter, string east, string west)
    {
        var queue = new RegistrationEmailQueue(Options.Create(new IdentityConfirmationOptions { ResendTenantRouteParameter = tenantParameter }));
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        var http = new DefaultHttpContext();
        var log = Substitute.For<IScopedLog>();
        http.Features.Set(log);
        http.Request.Host = new HostString("example.test");
        http.Request.PathBase = "/gateway";
        http.Request.RouteValues["tenant"] = "east";
        http.Request.RouteValues["controller"] = "Register";
        http.Request.RouteValues["action"] = "ResendConfirmationEmail";
        const string email = "pending@example.test";
        log.CorrelationId.Returns("first-request");
        queue.TryEnqueue<IdentityUser>(http, email, endpoint).Should().BeTrue();
        log.CorrelationId.Returns("later-request");
        http.Request.RouteValues.Clear();
        http.Request.RouteValues["page"] = "/User/ResendConfirmationEmail";
        http.Request.RouteValues["tenant"] = "east";
        queue.TryEnqueue<IdentityUser>(http, email.ToUpperInvariant(), endpoint).Should().BeTrue();
        http.Request.RouteValues["tenant"] = "west";
        queue.TryEnqueue<IdentityUser>(http, email, endpoint).Should().BeTrue();
        queue.TryEnqueue<IdentityUser<string>>(http, email, endpoint).Should().BeTrue();
        foreach (var name in new[] { "four", "five", "suppressed" })
            queue.TryEnqueue<IdentityUser>(http, $"{name}@example.test", endpoint).Should().BeTrue();
        log.Received(1).Add("IdentityMailSuppressionReason", "CallerLimit");
        http.Connection.RemoteIpAddress = IPAddress.Loopback;
        queue.TryEnqueue<IdentityUser>(http, "other-caller@example.test", endpoint).Should().BeTrue();

        queue.Requests.Complete();
        var items = new List<Recipient>(6);
        await queue.Requests.RunAsync((request, _) =>
        {
            request.Diagnostics.OriginCorrelationId.Should().Be(items.Count == 0 ? "first-request" : "later-request");
            items.Add(new(request.Key.Tenant, request.Email));
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan, cancellationToken: TestContext.Current.CancellationToken);
        items.Should().Equal(new Recipient(east, email), new Recipient(west, email), new Recipient(west, email),
            new Recipient(west, "four@example.test"), new Recipient(west, "five@example.test"), new Recipient(west, "other-caller@example.test"));
    }

    [Fact]
    public void Full_Queue_Should_Return_Capacity_Pressure_For_Duplicates_And_Missing_Tenants()
    {
        var queue = new RegistrationEmailQueue(Options.Create(new IdentityConfirmationOptions { ResendTenantRouteParameter = "tenant" }));
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        var http = new DefaultHttpContext();
        var log = Substitute.For<IScopedLog>();
        http.Features.Set(log);
        const string email = "pending@example.test";
        queue.TryEnqueue<IdentityUser>(http, email, endpoint).Should().BeTrue();
        log.Received(1).Add("IdentityMailSuppressionReason", "MissingTenant");
        for (var i = 1; i <= 128; i++)
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse($"192.0.2.{i}");
            http.Request.RouteValues["tenant"] = $"tenant-{i}";
            queue.TryEnqueue<IdentityUser>(http, email, endpoint).Should().BeTrue();
        }
        queue.TryEnqueue<IdentityUser>(http, email, endpoint).Should().BeFalse();
        http.Request.RouteValues.Clear();
        queue.TryEnqueue<IdentityUser>(http, email, endpoint).Should().BeFalse();
    }

    [Fact]
    public void Abandoned_Registration_Should_Release_Exactly_One_Slot()
    {
        var queue = new RegistrationEmailQueue();
        using var reservation = queue.ReserveRegistration(new DefaultHttpContext());
        var other = new DefaultHttpContext();
        for (var i = 1; i < 128; i++)
        {
            other.Connection.RemoteIpAddress = IPAddress.Parse($"192.0.2.{i}");
            queue.TryEnqueue<IdentityUser>(other, $"pending-{i}@example.test", null).Should().BeTrue();
        }
        queue.TryEnqueue<IdentityUser>(other, "last@example.test", null).Should().BeFalse();
        reservation.Dispose();
        reservation.Dispose();
        queue.TryEnqueue<IdentityUser>(other, "last@example.test", null).Should().BeTrue();
        queue.ReserveCaller(other).Should().Be(IdentityEmailAdmission.QueueUnavailable);
    }

    [Fact]
    public void Disposed_Reservation_Should_Clear_Feature_And_Allow_Later_Enqueue_On_Same_Request()
    {
        var queue = new RegistrationEmailQueue();
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        var http = new DefaultHttpContext();
        var capacity = queue.Requests.AvailableSlots;

        using (var abandoned = queue.ReserveRegistration(http))
        {
            abandoned.Admission.Should().Be(IdentityEmailAdmission.Acknowledged);
            http.Features.Get<IdentityMailReservation>().Should().BeSameAs(abandoned);
            queue.Requests.AvailableSlots.Should().Be(capacity - 1);
        }

        http.Features.Get<IdentityMailReservation>().Should().BeNull();
        queue.Requests.AvailableSlots.Should().Be(capacity);
        queue.TryEnqueue<IdentityUser>(http, "later@example.test", endpoint).Should().BeTrue();
        queue.Requests.AvailableSlots.Should().Be(capacity - 1);

        // Disposing a superseded reservation must not clear or break the newer active reservation.
        var superseded = queue.ReserveRegistration(http);
        using var active = queue.ReserveRegistration(http);
        superseded.Dispose();
        http.Features.Get<IdentityMailReservation>().Should().BeSameAs(active);
        queue.TryEnqueue<IdentityUser>(http, "active@example.test", endpoint).Should().BeTrue();
        http.Features.Get<IdentityMailReservation>().Should().BeNull();
    }

    [Fact]
    public async Task Registration_Should_Only_Reserve_Slots_Already_Returned_To_The_Work_Queue()
    {
        var queue = new RegistrationEmailQueue();
        var http = new DefaultHttpContext();
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        var capacity = queue.Requests.AvailableSlots;
        for (var i = 2; i < capacity; i++)
            queue.TryQueueInitialPasswordCode<IdentityUser>(http, $"pending-{i}@example.test").Should().BeTrue();

        var registration = new DefaultHttpContext();
        using var reservation = queue.ReserveRegistration(registration);
        reservation.Admission.Should().Be(IdentityEmailAdmission.Acknowledged);
        reservation.Suppressed.Should().BeFalse();
        var first = true;
        await queue.Requests.RunAsync((request, _) =>
        {
            if (!first) return Task.CompletedTask;
            first = false;
            // Model one occupied slot whose pending key has already been removed.
            queue.Requests.TryEnqueue(request).Should().BeTrue();
            using var blocked = queue.ReserveRegistration(http);
            blocked.Admission.Should().Be(IdentityEmailAdmission.QueueUnavailable);
            queue.TryEnqueue<IdentityUser>(registration, "reserved@example.test", endpoint).Should().BeTrue();
            queue.Requests.Complete();
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan, cancellationToken: TestContext.Current.CancellationToken);
        queue.Requests.AvailableSlots.Should().Be(capacity);
    }

    [Fact]
    public void Rejected_Direct_Enqueue_Should_Not_Consume_Caller_Quota()
    {
        var queue = new RegistrationEmailQueue(clock: new TestTimeProvider());
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        var http = new DefaultHttpContext();
        var log = Substitute.For<IScopedLog>();
        http.Features.Set(log);
        List<IDisposable> held = [];
        try
        {
            while (queue.Requests.TryReserve() is { } slot) held.Add(slot);
            for (var i = 0; i < 6; i++)
                queue.TryEnqueue<IdentityUser>(http, $"rejected-{i}@example.test", endpoint).Should().BeFalse();
        }
        finally
        {
            foreach (var slot in held) slot.Dispose();
        }
        for (var i = 0; i < 5; i++)
        {
            queue.TryEnqueue<IdentityUser>(http, $"accepted-{i}@example.test", endpoint, null, null, out var suppressed).Should().BeTrue();
            suppressed.Should().BeFalse();
        }
        log.DidNotReceive().Add("IdentityMailSuppressionReason", "CallerLimit");
    }

    [Fact]
    public void ReserveSubmission_Should_Not_Consume_Caller_Quota_On_Missing_Tenant_Or_Unavailable_Queue()
    {
        var options = Options.Create(new IdentityConfirmationOptions { ResendTenantRouteParameter = "tenant" });
        var queue = new RegistrationEmailQueue(options);
        var http = new DefaultHttpContext();
        var log = Substitute.For<IScopedLog>();
        http.Features.Set(log);

        for (var i = 0; i < 6; i++)
        {
            using var missingTenant = queue.ReserveRegistration(http);
            missingTenant.Admission.Should().Be(IdentityEmailAdmission.Acknowledged);
            missingTenant.Suppressed.Should().BeTrue();
            queue.ReserveCaller(http).Should().Be(IdentityEmailAdmission.Acknowledged);
        }

        log.Received(6).Add("IdentityMailSuppressionReason", "MissingTenant");
        log.DidNotReceive().Add("IdentityMailSuppressionReason", "CallerLimit");

        http.Request.RouteValues["tenant"] = "east";
        List<IDisposable> heldSlots = [];
        try
        {
            while (queue.Requests.TryReserve() is { } slot)
                heldSlots.Add(slot);

            for (var i = 0; i < 6; i++)
            {
                using var unavailable = queue.ReserveRegistration(http);
                unavailable.Admission.Should().Be(IdentityEmailAdmission.QueueUnavailable);
                unavailable.Suppressed.Should().BeFalse();
            }
        }
        finally
        {
            foreach (var slot in heldSlots) slot.Dispose();
        }

        for (var i = 0; i < 5; i++)
        {
            using var allowed = queue.ReserveRegistration(http);
            allowed.Admission.Should().Be(IdentityEmailAdmission.Acknowledged);
            allowed.Suppressed.Should().BeFalse();
        }

        using var limited = queue.ReserveRegistration(http);
        limited.Suppressed.Should().BeTrue();
        log.Received(1).Add("IdentityMailSuppressionReason", "CallerLimit");
    }

    [Fact]
    public void Recipient_Cooldown_Should_Outlive_1024_Other_Deliveries_Until_Expiry()
    {
        var clock = new TestTimeProvider();
        var options = Options.Create(new IdentityConfirmationOptions { ResendTenantRouteParameter = "tenant" });
        var queue = new RegistrationEmailQueue(options, clock);
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        var http = new DefaultHttpContext();
        http.Request.PathBase = "/gateway";
        http.Request.RouteValues["tenant"] = "one";
        for (var i = 0; i <= 1024; i++)
            queue.MarkDelivered(new RegistrationEmailKey(typeof(IdentityUser), http.Request.Host, http.Request.PathBase.Value, "one", $"USER-{i}@EXAMPLE.TEST", false));

        const string email = "user-0@example.test";
        queue.TryEnqueue<IdentityUser>(http, email, endpoint, null, null, out var suppressed).Should().BeTrue();
        suppressed.Should().BeTrue();
        clock.Advance(TimeSpan.FromMinutes(1));
        queue.TryEnqueue<IdentityUser>(http, email, endpoint, null, null, out suppressed).Should().BeTrue();
        suppressed.Should().BeFalse();
    }

    [Fact]
    public void Initial_Password_Code_Should_Respect_Tenant_And_Recipient_Limits()
    {
        var options = Options.Create(new IdentityConfirmationOptions { ResendTenantRouteParameter = "tenant" });
        var queue = new RegistrationEmailQueue(options);
        var http = new DefaultHttpContext();
        const string email = "owner@example.test";
        var log = Substitute.For<IScopedLog>();
        http.Features.Set(log);
        var capacity = queue.Requests.AvailableSlots;
        queue.TryQueueInitialPasswordCode<IdentityUser>(http, email).Should().BeTrue();
        log.Received(1).Add("IdentityMailSuppressionReason", "MissingTenant");
        queue.Requests.AvailableSlots.Should().Be(capacity);
        http.Request.RouteValues["tenant"] = "one";
        queue.MarkDelivered(new RegistrationEmailKey(typeof(IdentityUser), http.Request.Host, http.Request.PathBase.Value, "one", email.ToUpperInvariant(), true));
        queue.TryQueueInitialPasswordCode<IdentityUser>(http, email).Should().BeTrue();
        log.Received(1).Add("IdentityMailSuppressionReason", "RecipientCooldown");
        queue.Requests.AvailableSlots.Should().Be(capacity);
        http.Request.RouteValues["tenant"] = "two";
        queue.TryQueueInitialPasswordCode<IdentityUser>(http, email).Should().BeTrue();
        queue.Requests.AvailableSlots.Should().Be(capacity - 1);
    }

    [Fact]
    public async Task Bounded_Caller_Tracking_Should_Preserve_Active_Limits_And_Bound_Overflow()
    {
        var clock = new TestTimeProvider();
        var queue = new RegistrationEmailQueue(clock: clock);
        var http = new DefaultHttpContext();
        var log = Substitute.For<IScopedLog>();
        http.Features.Set(log);
        var first = IPAddress.Parse("10.0.0.0");
        http.Connection.RemoteIpAddress = first;
        for (var i = 0; i < 5; i++)
        {
            using var reservation = queue.ReserveRegistration(http);
            reservation.Suppressed.Should().BeFalse();
        }
        for (var i = 1; i < 1024; i++)
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse($"10.0.{i / 256}.{i % 256}");
            queue.ReserveCaller(http).Should().Be(IdentityEmailAdmission.Acknowledged);
        }
        http.Connection.RemoteIpAddress = IPAddress.Loopback;
        queue.ReserveCaller(http).Should().Be(IdentityEmailAdmission.Acknowledged);
        queue.TryEnqueue<IdentityUser>(http, "pending@example.test", null).Should().BeTrue();
        http.Request.RouteValues["page"] = "/User/ForgotPassword";
        queue.TryEnqueue<IdentityUser>(http, "pending@example.test", null).Should().BeTrue();
        http.Request.RouteValues.Clear();
        for (var i = 1; i < 5; i++)
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse($"192.0.2.{i}");
            using var reservation = queue.ReserveRegistration(http);
            reservation.Suppressed.Should().BeFalse();
        }
        http.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.5");
        using var overflow = queue.ReserveRegistration(http);
        overflow.Suppressed.Should().BeTrue();
        http.Connection.RemoteIpAddress = first;
        using var returning = queue.ReserveRegistration(http);
        returning.Suppressed.Should().BeTrue();
        log.Received(2).Add("IdentityMailSuppressionReason", "CallerLimit");

        clock.Advance(TimeSpan.FromMinutes(1));
        using var renewed = queue.ReserveRegistration(http);
        renewed.Suppressed.Should().BeFalse();
        var confirmation = new ApiEndpoint(typeof(object), "ConfirmEmail");
        http.Request.RouteValues["tenant"] = "east";
        http.Request.RouteValues["action"] = "confirm";
        queue.TryEnqueue<IdentityUser>(http, "pending@example.test", confirmation).Should().BeTrue();
        http.Request.RouteValues["action"] = "other";
        queue.TryEnqueue<IdentityUser>(http, "pending@example.test", confirmation).Should().BeTrue();
        queue.TryEnqueue<IdentityUser>(http, "pending@example.test", null).Should().BeTrue();
        http.Request.RouteValues["tenant"] = "west";
        queue.TryEnqueue<IdentityUser>(http, "pending@example.test", null).Should().BeTrue();

        queue.Requests.Complete();
        var deliveries = new List<DeliveryKind>(4);
        await queue.Requests.RunAsync((request, _) =>
        {
            deliveries.Add(new(request.Key.Tenant, request.Key.IsRecovery));
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan, cancellationToken: TestContext.Current.CancellationToken);
        deliveries.Should().Equal(new DeliveryKind(string.Empty, true), new DeliveryKind("?TENANT=east", false),
            new DeliveryKind("?TENANT=east", true), new DeliveryKind("?TENANT=west", true));
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Prefix_Coalescing_Should_Respect_Deployment_Casing_And_Preserve_The_Original_Path(bool ignoreCase)
    {
        var queue = new RegistrationEmailQueue(Options.Create(new IdentityConfirmationOptions { IgnoreResendPathBaseCase = ignoreCase }));
        var http = new DefaultHttpContext();
        foreach (var prefix in DistinctPrefixes)
        {
            http.Request.PathBase = prefix;
            queue.TryEnqueue<IdentityUser>(http, "user@example.test", null).Should().BeTrue();
        }
        queue.Requests.Complete();
        var prefixes = new List<string?>();
        await queue.Requests.RunAsync((request, _) =>
        {
            prefixes.Add(request.PathBase.Value);
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan, cancellationToken: TestContext.Current.CancellationToken);
        prefixes.Should().Equal(ignoreCase ? CoalescedPrefix : DistinctPrefixes);
    }

    [Theory]
    [DataInlineUnit(true, "none")]
    [DataInlineUnit(false, "none")]
    [DataInlineUnit(false, "scoped")]
    [DataInlineUnit(false, "factory")]
    [DataInlineUnit(false, "warning")]
    [DataInlineUnit(false, "disposal")]
    [DataInlineUnit(false, "stalled-disposal")]
    public async Task Stalled_Resend_Should_Keep_Its_Scope_Without_Blocking_The_Queue_Or_Shutdown(bool stopDuringDelivery, string diagnosticFailure)
    {
        using var settings = diagnosticFailure == "scoped" ? SettingsProvider.Development() : null;
        var services = new ServiceCollection();
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        IdentityEmailDelivery.RegisterFallback<IdentityUser>(services);
        services.Configure<IdentityConfirmationOptions>(options =>
            options.ResendDeliveryTimeout = stopDuringDelivery ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(1));
        services.AddIdentityCore<IdentityUser>();
        var timeoutWarning = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var workerLog = new RecordingLogger<RegistrationEmailWorker>(LogLevel.Warning, entry =>
        {
            if (entry.Message.Contains("Queued email delivery timed out."))
                timeoutWarning.TrySetResult(entry.Message);
        });
        AddWorkerLogger(services, workerLog);
        var disposalStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDiagnostics = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeoutWarningScopes = 0;
        if (diagnosticFailure == "scoped")
        {
            services.AddScoped<IScopedLog>(_ => new ScopedLog(settings!));
        }
        else if (diagnosticFailure != "none")
        {
            services.AddScoped<IScopedLog>(scope =>
            {
                var log = Substitute.For<IScopedLog, IAsyncDisposable>();
                if (scope.GetRequiredService<IHttpContextAccessor>().HttpContext != null) return log;
                if (diagnosticFailure == "factory") throw new InvalidOperationException("Diagnostics require a request.");
                if (diagnosticFailure == "disposal")
                {
                    log.ReturnsForAll<ValueTask>(_ => ValueTask.FromException(new InvalidOperationException("Diagnostics scope failed.")));
                    return log;
                }
                if (diagnosticFailure == "stalled-disposal")
                {
                    Interlocked.Increment(ref timeoutWarningScopes);
                    log.ReturnsForAll<ValueTask>(_ =>
                    {
                        disposalStarted.TrySetResult();
                        return new ValueTask(releaseDiagnostics.Task);
                    });
                    return log;
                }
                log.When(s => s.AddWarning(Arg.Any<string>(), Arg.Any<Exception?>()))
                    .Do(_ => throw new InvalidOperationException("Warning sink unavailable."));
                return log;
            });
        }
        const string email = "pending@example.test";
        var firstDisposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        services.AddScoped<IUserStore<IdentityUser>>(scope =>
        {
            var store = Substitute.For<IUserEmailStore<IdentityUser>>();
            var user = new IdentityUser { Email = email };
            store.FindByEmailAsync(email.ToUpperInvariant(), Arg.Any<CancellationToken>()).Returns(user);
            store.GetEmailAsync(user, Arg.Any<CancellationToken>()).Returns(email);
            if (scope.GetRequiredService<IHttpContextAccessor>().HttpContext!.Request.Host.Host == "first.example.test")
                store.When(s => s.Dispose()).Do(_ => firstDisposed.TrySetResult());
            return store;
        });
        var first = new TaskCompletionSource<HttpContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var afterTimeouts = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = Substitute.For<IIdentityConfirmationService>();
        sender.SendConfirmationEmailAsync(Arg.Any<IdentityUser>(), Arg.Any<UserManager<IdentityUser>>(), Arg.Any<HttpContext>(), endpoint, email)
            .Returns(call =>
            {
                var http = call.Arg<HttpContext>();
                if (http.Request.Host.Host == "first.example.test")
                {
                    first.TrySetResult(http);
                    return release.Task;
                }
                if (http.Request.Host.Host == "another-timeout.example.test")
                    return Task.Delay(Timeout.Infinite, http.RequestAborted);
                if (http.Request.Host.Host == "after-timeouts.example.test") afterTimeouts.TrySetResult();
                second.TrySetResult();
                return Task.CompletedTask;
            });
        services.AddSingleton(sender);
        await using var provider = services.BuildServiceProvider();
        var worker = GetWorker(provider);
        var limit = TimeSpan.FromSeconds(10);
        using var shutdown = new CancellationTokenSource();
        await worker.StartAsync(CancellationToken.None);
        try
        {
            var http = new DefaultHttpContext { RequestServices = provider };
            var origin = Substitute.For<IScopedLog>();
            origin.CorrelationId.Returns("timeout-origin");
            http.Features.Set(origin);
            http.Request.Host = new HostString("first.example.test");
            IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, email, endpoint);
            var stalled = await first.Task.WaitAsync(limit);
            origin.CorrelationId.Returns("next-origin");
            if (!stopDuringDelivery)
            {
                http.Request.Host = new HostString("second.example.test");
                IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, email, endpoint);
                await second.Task.WaitAsync(limit);
                if (diagnosticFailure == "stalled-disposal")
                {
                    await disposalStarted.Task.WaitAsync(limit);
                    http.Request.Host = new HostString("another-timeout.example.test");
                    IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, email, endpoint);
                    http.Request.Host = new HostString("after-timeouts.example.test");
                    IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, email, endpoint);
                    await afterTimeouts.Task.WaitAsync(limit);
                    await worker.StopAsync(CancellationToken.None).WaitAsync(limit);
                    Volatile.Read(ref timeoutWarningScopes).Should().Be(1);
                    releaseDiagnostics.TrySetException(new InvalidOperationException("Diagnostic disposer failed."));
                }
                var warning = await timeoutWarning.Task.WaitAsync(limit);
                warning.Should().Contain("timeout-origin").And.NotContain("next-origin");
                if (diagnosticFailure == "scoped")
                    warning.Should().Contain(nameof(TimeoutException));
                else
                    warning.Should().StartWith("Queued email delivery timed out.");
            }
            var stopping = worker.StopAsync(shutdown.Token);
            if (stopDuringDelivery)
            {
                // The host gives active deliveries a chance to drain before cancelling.
                stopping.IsCompleted.Should().BeFalse();
                stalled.RequestAborted.IsCancellationRequested.Should().BeFalse();
                var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var registration = stalled.RequestAborted.Register(() => cancelled.TrySetResult());
                await shutdown.CancelAsync();
                await cancelled.Task.WaitAsync(limit);
            }
            await stopping.WaitAsync(limit);
            stalled.RequestAborted.IsCancellationRequested.Should().BeTrue();
            firstDisposed.Task.IsCompleted.Should().BeFalse();
            stalled.RequestServices.GetRequiredService<UserManager<IdentityUser>>().Should().NotBeNull();
        }
        finally
        {
            release.TrySetResult();
            releaseDiagnostics.TrySetResult();
            await worker.StopAsync(shutdown.Token).WaitAsync(limit);
        }
        await firstDisposed.Task.WaitAsync(limit);
    }

    [Fact]
    public async Task Standard_Host_Worker_Should_Resolve_Each_Store_With_Its_Origin_And_Continue_After_A_Delivery_Failure()
    {
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection().AddLogging();
        services.AddScoped<IScopedLog>(_ => new ScopedLog(settings));
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        IdentityEmailDelivery.RegisterFallback<IdentityUser>(services);
        services.AddIdentityCore<IdentityUser>();
        const string email = "pending@example.test";
        services.AddScoped<IUserStore<IdentityUser>>(scope =>
        {
            var origin = scope.GetRequiredService<IHttpContextAccessor>().HttpContext!.Request.Host.Host;
            var user = new IdentityUser { Id = origin, Email = email };
            var store = Substitute.For<IUserEmailStore<IdentityUser>>();
            store.FindByEmailAsync(email.ToUpperInvariant(), Arg.Any<CancellationToken>()).Returns(user);
            store.GetEmailAsync(user, Arg.Any<CancellationToken>()).Returns(email);
            return store;
        });
        var firstStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var capturedContexts = new List<ExecutionContext>();
        var deliveryLogs = new List<IReadOnlyDictionary<string, object>>();
        var confirmation = Substitute.For<IIdentityConfirmationService>();
        confirmation.SendConfirmationEmailAsync(Arg.Any<IdentityUser>(), Arg.Any<UserManager<IdentityUser>>(), Arg.Any<HttpContext>(), endpoint, email)
            .Returns(call =>
            {
                var user = call.Arg<IdentityUser>();
                capturedContexts.Add(ExecutionContext.Capture()!);
                deliveryLogs.Add(call.Arg<HttpContext>().Features.Get<IScopedLog>()!.GetLogs());
                if (user.Id == "first.example.test")
                {
                    firstStarted.SetResult(call.Arg<HttpContext>().RequestAborted);
                    return firstDelivery.Task;
                }
                received.TrySetResult(user.Id);
                return Task.CompletedTask;
            });
        services.AddSingleton(confirmation);
        await using var provider = services.BuildServiceProvider();

        var worker = GetWorker(provider);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            var http = new DefaultHttpContext { RequestServices = provider };
            var originLog = new ScopedLog(settings);
            http.Features.Set<IScopedLog>(originLog);
            foreach (var host in new[] { "first.example.test", "second.example.test" })
            {
                http.Request.Host = new HostString(host);
                IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, email, endpoint)
                    .Should().Be(IdentityEmailAdmission.Acknowledged);
                http.Features.Set<IScopedLog>(null);
            }
            var limit = TimeSpan.FromSeconds(10);
            var active = await firstStarted.Task.WaitAsync(limit);
            var stopping = worker.StopAsync(CancellationToken.None);
            stopping.IsCompleted.Should().BeFalse();
            active.IsCancellationRequested.Should().BeFalse();
            IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, "late@example.test", endpoint)
                .Should().Be(IdentityEmailAdmission.QueueUnavailable);
            firstDelivery.SetException(new SmtpDeliveryException(SmtpDeliveryStage.Send));
            (await received.Task.WaitAsync(limit)).Should().Be("second.example.test");
            await stopping.WaitAsync(limit);
            worker.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue();
            active.IsCancellationRequested.Should().BeFalse();
            var accessor = provider.GetRequiredService<IHttpContextAccessor>();
            capturedContexts.Should().HaveCount(2);
            deliveryLogs[0]["OriginCorrelationId"].Should().Be(originLog.CorrelationId);
            deliveryLogs[0]["CorrelationId"].Should().NotBe(originLog.CorrelationId);
            deliveryLogs[1].Should().NotContainKey("OriginCorrelationId");
            foreach (var captured in capturedContexts)
                ExecutionContext.Run(captured, _ => accessor.HttpContext.Should().BeNull(), null);
            await confirmation.Received(1).SendConfirmationEmailAsync(Arg.Is<IdentityUser>(user => user.Id == "first.example.test"),
                Arg.Any<UserManager<IdentityUser>>(), Arg.Any<HttpContext>(), endpoint, email);
        }
        finally
        {
            firstDelivery.TrySetResult();
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Theory]
    [DataInlineUnit("account-42", false, true)]
    [DataInlineUnit("184297", true, true)]
    [DataInlineUnit("+12025550123", false, true)]
    [DataInlineUnit("202-555-0123", true, true)]
    [DataInlineUnit("private-id@example.test", false, false)]
    [DataInlineUnit("private-id@example.test", true, false)]
    public async Task Change_Delivery_Warnings_Should_Trace_The_Origin_And_Preserve_Non_Email_Ids(
        string id, bool scoped, bool expectId)
    {
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        if (scoped) services.AddScoped<IScopedLog>(_ => new ScopedLog(settings));
        var logger = new RecordingLogger<RegistrationEmailWorker>(LogLevel.Warning);
        AddWorkerLogger(services, logger);
        await using var provider = services.BuildServiceProvider();
        var queue = provider.GetRequiredService<RegistrationEmailQueue>();
        var http = new DefaultHttpContext();
        var origin = Substitute.For<IScopedLog>();
        origin.CorrelationId.Returns("change-origin");
        http.Features.Set(origin);
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        queue.TryEnqueue<IdentityUser>(http, "private@example.test", endpoint, id, "stamp-probe", out _)
            .Should().BeTrue();
        queue.Requests.Complete();

        // Missing UserManager triggers a delivery warning without an SMTP connection.
        var worker = GetWorker(provider);
        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        var warning = logger.Messages.Should().ContainSingle().Which;
        warning.Should().NotContain("private@example.test").And.NotContain("stamp-probe");
        if (!expectId) warning.Should().NotContain(id);
        if (!scoped)
        {
            warning.Should().Contain("OriginCorrelationId=change-origin");
            if (expectId) warning.Should().Contain($"ChangeUserId={id}");
            return;
        }

        var fields = JsonSerializer.Deserialize<JsonElement>(warning);
        fields.GetProperty("OriginCorrelationId").GetString().Should().Be("change-origin");
        fields.GetProperty("CorrelationId").GetString().Should().NotBeNullOrWhiteSpace().And.NotBe("change-origin");
        if (expectId) fields.GetProperty("ChangeUserId").GetString().Should().Be(id);
        else fields.TryGetProperty("ChangeUserId", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Email_Based_Ids_Should_Still_Select_The_Account_And_Coalesce_Only_Matching_Requests()
    {
        const string firstId = "first@example.test";
        const string secondId = "second@example.test";
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        services.AddIdentityCore<IdentityUser>();
        var store = Substitute.For<IUserStore<IdentityUser>>();
        store.FindByIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((IdentityUser?)null);
        services.AddSingleton(store);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var queue = provider.GetRequiredService<RegistrationEmailQueue>();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        foreach (var id in new[] { firstId, firstId, secondId })
            queue.TryEnqueue<IdentityUser>(http, "new@example.test", endpoint, id, "stamp", out _).Should().BeTrue();
        queue.Requests.Complete();

        await queue.Requests.RunAsync(async (request, _) =>
        {
            request.Diagnostics.ChangeUserId.Should().BeNull();
            request.Key.ChangeUserId.Should().BeNull();
            await request.DeliverAsync(http);
        }, Timeout.InfiniteTimeSpan, cancellationToken: TestContext.Current.CancellationToken);

        await store.Received(1).FindByIdAsync(firstId, Arg.Any<CancellationToken>());
        await store.Received(1).FindByIdAsync(secondId, Arg.Any<CancellationToken>());
    }

    [Theory]
    [DataInlineUnit(false, SmtpDeliveryStage.Send, null)]
    [DataInlineUnit(true, SmtpDeliveryStage.Connect, 421)]
    public async Task Change_Security_Notice_Failure_Should_Be_Sanitized_And_Log_Distinct_Warning(
        bool smtpException, SmtpDeliveryStage expectedStage, int? expectedStatus)
    {
        const string currentEmail = "current@example.test";
        const string newEmail = "new@example.test";
        using var settings = SettingsProvider.Development();
        var transport = Substitute.For<IEmailSender>();
        transport.SendEmailAsync(currentEmail, "Email change requested", Arg.Any<string>())
            .Returns(_ => Task.FromException(smtpException
                ? new SmtpDeliveryException(expectedStage, expectedStatus)
                : new InvalidOperationException($"Transport error for {currentEmail}")));

        var services = CreateChangeNoticeServices(currentEmail, newEmail, transport, out var user, out var confirmation);
        services.AddScoped<IScopedLog>(_ => new ScopedLog(settings));
        var logger = new RecordingLogger<RegistrationEmailWorker>(LogLevel.Warning);
        AddWorkerLogger(services, logger);

        await using var provider = services.BuildServiceProvider();
        var queue = provider.GetRequiredService<RegistrationEmailQueue>();
        var originHttp = new DefaultHttpContext();
        var origin = Substitute.For<IScopedLog>();
        origin.CorrelationId.Returns("change-notice-origin");
        originHttp.Features.Set(origin);
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");

        queue.TryEnqueue<IdentityUser>(originHttp, newEmail, endpoint, user.Id, "stamp", out var firstSuppressed).Should().BeTrue();
        firstSuppressed.Should().BeFalse();
        queue.Requests.Complete();

        var worker = GetWorker(provider);
        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        await confirmation.Received(1).SendConfirmationEmailAsync(user, Arg.Any<UserManager<IdentityUser>>(),
            Arg.Any<HttpContext>(), endpoint, newEmail, isChange: true);
        await transport.Received(1).SendEmailAsync(currentEmail, "Email change requested", Arg.Any<string>());

        var warning = logger.Messages.Should().ContainSingle().Which;
        warning.Should().Contain($"Email change security notice delivery failed during {expectedStage}.");
        warning.Should().NotContain("Confirmation email resend failed");
        warning.Should().NotContain(currentEmail).And.NotContain(newEmail);

        var fields = JsonSerializer.Deserialize<JsonElement>(warning);
        fields.GetProperty("OriginCorrelationId").GetString().Should().Be("change-notice-origin");
        fields.GetProperty("ChangeUserId").GetString().Should().Be(user.Id);
        fields.GetProperty("SmtpDeliveryStage").GetString().Should().Be(expectedStage.ToString());
        if (expectedStatus is { } status)
            fields.GetProperty("SmtpStatusCode").GetInt32().Should().Be(status);
        else
            fields.TryGetProperty("SmtpStatusCode", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Change_Security_Notice_Should_Preserve_Request_Cancellation()
    {
        const string currentEmail = "current@example.test";
        const string newEmail = "new@example.test";
        using var cts = new CancellationTokenSource();
        var transport = Substitute.For<IEmailSender>();
        transport.SendEmailAsync(currentEmail, "Email change requested", Arg.Any<string>())
            .Returns(_ =>
            {
                cts.Cancel();
                return Task.FromCanceled(cts.Token);
            });

        var services = CreateChangeNoticeServices(currentEmail, newEmail, transport, out var user, out _);

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var queue = provider.GetRequiredService<RegistrationEmailQueue>();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider, RequestAborted = cts.Token };
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");

        queue.TryEnqueue<IdentityUser>(http, newEmail, endpoint, user.Id, "stamp", out _).Should().BeTrue();
        queue.Requests.Complete();

        Func<Task> deliver = () => queue.Requests.RunAsync((request, _) => request.DeliverAsync(http), Timeout.InfiniteTimeSpan,
            cancellationToken: TestContext.Current.CancellationToken);
        await deliver.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Worker_Should_Continue_After_Async_Disposal_And_Logger_Failure()
    {
        var services = new ServiceCollection();
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        IdentityEmailDelivery.RegisterFallback<IdentityUser>(services);
        services.AddIdentityCore<IdentityUser>();
        var workerLog = new RecordingLogger<RegistrationEmailWorker>(LogLevel.Warning);
        AddWorkerLogger(services, new FailFirstLogger(workerLog));
        const string email = "pending@example.test";
        services.AddScoped<IUserStore<IdentityUser>>(scope =>
        {
            var origin = scope.GetRequiredService<IHttpContextAccessor>().HttpContext!.Request.Host.Host;
            var user = new IdentityUser { Id = origin, Email = email };
            var store = Substitute.For<IUserEmailStore<IdentityUser>>();
            store.FindByEmailAsync(email.ToUpperInvariant(), Arg.Any<CancellationToken>()).Returns(user);
            store.GetEmailAsync(user, Arg.Any<CancellationToken>()).Returns(email);
            return store;
        });
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstAttempts = 0;
        var disposalHosts = new ConcurrentQueue<string?>();
        var disposalContexts = new ConcurrentQueue<ExecutionContext>();
        services.AddScoped<IIdentityConfirmationService>(scope =>
        {
            var confirmation = Substitute.For<IIdentityConfirmationService, IAsyncDisposable>();
            var accessor = scope.GetRequiredService<IHttpContextAccessor>();
            var host = accessor.HttpContext!.Request.Host.Host;
            confirmation.ReturnsForAll<ValueTask>(_ =>
            {
                disposalHosts.Enqueue(accessor.HttpContext?.Request.Host.Host);
                disposalContexts.Enqueue(ExecutionContext.Capture()!);
                return host == "first.example.test" ? ValueTask.FromException(new InvalidOperationException(email)) : ValueTask.CompletedTask;
            });
            confirmation.SendConfirmationEmailAsync(Arg.Any<IdentityUser>(), Arg.Any<UserManager<IdentityUser>>(), Arg.Any<HttpContext>(), endpoint, email)
                .Returns(call =>
                {
                    var user = call.Arg<IdentityUser>();
                    if (user.Id == "first.example.test")
                        return Interlocked.Increment(ref firstAttempts) == 1
                            ? Task.FromException(new SmtpDeliveryException(SmtpDeliveryStage.Send))
                            : Task.CompletedTask;
                    received.TrySetResult(user.Id);
                    return Task.CompletedTask;
                });
            return confirmation;
        });
        await using var provider = services.BuildServiceProvider();

        var worker = GetWorker(provider);
        var cancellationToken = TestContext.Current.CancellationToken;
        await worker.StartAsync(cancellationToken);
        try
        {
            var http = new DefaultHttpContext { RequestServices = provider, RequestAborted = cancellationToken };
            foreach (var host in new[] { "first.example.test", "second.example.test" })
            {
                http.Request.Host = new HostString(host);
                IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, email, endpoint);
            }
            (await received.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken)).Should().Be("second.example.test");
            workerLog.Messages.Should().ContainSingle(message => message == "Queued email scope cleanup failed after processing.");
            workerLog.Messages.Should().NotContain(message => message != null && message.Contains(email));
            http.Request.Host = new HostString("first.example.test");
            IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, email, endpoint)
                .Should().Be(IdentityEmailAdmission.Acknowledged);
        }
        finally
        {
            await worker.StopAsync(cancellationToken);
        }

        firstAttempts.Should().Be(2);
        disposalHosts.Should().Equal("first.example.test", "second.example.test", "first.example.test");
        var accessor = provider.GetRequiredService<IHttpContextAccessor>();
        foreach (var captured in disposalContexts)
            ExecutionContext.Run(captured, _ => accessor.HttpContext.Should().BeNull(), null);
    }

    private static void AddWorkerLogger(IServiceCollection services, ILogger logger)
    {
        var factory = Substitute.For<ILoggerFactory>();
        factory.CreateLogger(Arg.Any<string>()).Returns(logger);
        services.AddSingleton(factory);
    }

    private static ServiceCollection CreateChangeNoticeServices(
        string currentEmail,
        string newEmail,
        IEmailSender transport,
        out IdentityUser user,
        out IIdentityConfirmationService confirmation)
    {
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        services.AddIdentityCore<IdentityUser>();

        user = new IdentityUser { Id = "account-42", Email = currentEmail, EmailConfirmed = true };
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        store.FindByEmailAsync(newEmail.ToUpperInvariant(), Arg.Any<CancellationToken>()).Returns((IdentityUser?)null);
        store.FindByNameAsync(newEmail.ToUpperInvariant(), Arg.Any<CancellationToken>()).Returns((IdentityUser?)null);
        store.GetEmailAsync(user, Arg.Any<CancellationToken>()).Returns(currentEmail);
        services.AddSingleton<IUserStore<IdentityUser>>(store);

        confirmation = Substitute.For<IIdentityConfirmationService>();
        services.AddSingleton(confirmation);
        services.AddSingleton<IEmailSender<IdentityUser>>(
            new IdentityMessageSender<IdentityUser>(transport, Options.Create(new IdentityConfirmationOptions())));
        return services;
    }

    private sealed class FailFirstLogger(ILogger inner) : ILogger
    {
        private int _calls;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);
        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (Interlocked.Increment(ref _calls) == 1)
                throw new InvalidOperationException("Logger sink unavailable.");

            inner.Log(logLevel, eventId, state, exception, formatter);
        }
    }
}
