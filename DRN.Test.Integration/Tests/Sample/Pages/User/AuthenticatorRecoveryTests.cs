using System.Security.Claims;
using System.Text.RegularExpressions;
using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Logging;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using DRN.Test.Utils.Testing;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Sample.Hosted.Identity;
using Sample.Infra.Databases.SampleIdentity;
using EmailTransport = Microsoft.AspNetCore.Identity.UI.Services.IEmailSender;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Sample.Pages.User;

public partial class AuthenticatorRecoveryTests
{
    private sealed class LookupFailures
    {
        internal string? FailIdFor { get; set; }
        internal bool FailNotice { get; set; }
        internal bool NoticeLookupFailed { get; set; }
    }

    private sealed class RecoveryStore(SampleIdentityContext context, IIdentityMfaSecretProtector protector, LookupFailures failures)
        : DrnProtectedUserStore<SampleUser, IdentityRole, SampleIdentityContext, string>(context, protector)
    {
        public override Task<string> GetUserIdAsync(SampleUser user, CancellationToken cancellationToken) =>
            user.Id == failures.FailIdFor
                ? throw new InvalidOperationException("Account ID lookup failed.")
                : base.GetUserIdAsync(user, cancellationToken);

        public override Task<string?> GetEmailAsync(SampleUser user, CancellationToken cancellationToken)
        {
            // Identity also reads the email when validating writes inside the transaction.
            if (!failures.FailNotice || IsAttemptActive) return base.GetEmailAsync(user, cancellationToken);
            failures.NoticeLookupFailed = true;
            throw new InvalidOperationException("Notice address lookup failed.");
        }
    }

    private static async Task<WebApplicationFactory<SampleProgram>> CreateApplicationAsync(DrnTestContext context,
        string? adminEmail, MfaTestClock clock, EmailTransport transport, ILogger<SampleSignInManager> log, ReplaySaveFailure? fault = null,
        LookupFailures? failures = null, params AttemptGate[] gates)
    {
        if (adminEmail != null) context.AddToConfiguration("Identity:InitialSystemAdminEmail", adminEmail);
        log.IsEnabled(LogLevel.Warning).Returns(true);
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            clock.Register(services);
            PageTestHelper.AddStubEmailSender(services);
            services.AddSingleton(transport);
            services.AddSingleton(log);
            foreach (var gate in gates) gate.Register(services);
            if (fault != null) services.ConfigureDbContext<SampleIdentityContext>(options => options.AddInterceptors(fault));
            if (failures != null)
            {
                services.AddSingleton(failures);
                services.Replace(ServiceDescriptor.Scoped<IUserStore<SampleUser>, RecoveryStore>());
            }
        }));
        if (adminEmail == null) await context.ContainerContext.BindExternalDependenciesAsync();
        else await InitialSetupDatabase.PrepareAsync(context, application, grantsAdmin: true);
        application.Server.PreserveExecutionContext = true;
        return application;
    }

    [Theory]
    [DataInline]
    public async Task Failed_Target_Id_Lookup_Should_Not_Attribute_Issuance_To_The_Administrator(DrnTestContext context)
    {
        var adminCredentials = CredentialsProvider.GenerateCredentials();
        var clock = new MfaTestClock();
        var transport = Substitute.For<EmailTransport>();
        var log = Substitute.For<ILogger<SampleSignInManager>>();
        var failures = new LookupFailures();
        var application = await CreateApplicationAsync(context, adminCredentials.EmailAddress, clock, transport, log, failures: failures);
        using var admin = application.CreateClient(new() { AllowAutoRedirect = false });
        using var seed = application.Services.CreateScope();
        var users = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var administrator = await PageTestHelper.CreateMfaUserAsync(users, adminCredentials);
        var target = await PageTestHelper.CreateMfaUserAsync(users);
        await PageTestHelper.SignInWithRecoveryCodeAsync(admin, users, administrator);
        failures.FailIdFor = target.User.Id;
        using var response = await PageTestHelper.PostFormAsync(admin, Get.Page.System.RecoverAuthenticator, new()
        {
            ["Email"] = target.Credentials.EmailAddress, ["TwoFactorCode"] = clock.Next(administrator.AuthenticatorKey)
        });
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var events = RecoveryEvents(log);
        events.Any(entry => entry.Contains($"(recovery_administrator_verified) for user {administrator.User.Id};", StringComparison.Ordinal))
            .Should().BeTrue();
        var failure = events.Single(entry => entry.Contains("(recovery_issuance_unavailable)", StringComparison.Ordinal));
        failure.Should().Contain("for user unavailable;");
        transport.ReceivedCalls().Any(call => call.GetArguments() is [_, "Replace your authenticator", _]).Should().BeFalse();
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Pending_Recovery_Should_Distinguish_A_Missing_Session_From_A_Failed_Id_Lookup(
        DrnTestContext context, bool replace)
    {
        var failures = new LookupFailures();
        var log = Substitute.For<ILogger<SampleSignInManager>>();
        var app = await CreateApplicationAsync(context, null, new MfaTestClock(), Substitute.For<EmailTransport>(), log, failures: failures);
        using var request = app.Services.CreateScope();
        var services = request.ServiceProvider;
        var manager = services.GetRequiredService<SignInManager<SampleUser>>();
        var scoped = services.GetRequiredService<IScopedLog>();
        manager.Context = new DefaultHttpContext { RequestServices = services };
        manager.Context.Features.Set(scoped);
        var recovery = services.GetRequiredService<AuthenticatorRecovery<SampleUser>>();
        Task<AuthenticatorRecoveryResult> SubmitAsync() => replace
            ? recovery.ReplaceAsync("ticket", "123456")
            : recovery.RedeemAsync("code");

        (await SubmitAsync()).Status.Should().Be(AuthenticatorRecoveryStatus.Rejected);
        RecoveryEvents(log).Single().Should().Contain("for user unknown;");
        scoped.GetLogs().ContainsKey("IdentityAuditCaptureUnavailable").Should().BeFalse();

        var (user, credentials, _) = await PageTestHelper.CreateMfaUserAsync(manager.UserManager);
        (await manager.PasswordSignInAsync(user, credentials.Password, false, true)).RequiresTwoFactor.Should().BeTrue();
        await manager.SignInForMfaChallengeAsync(user, services.GetRequiredService<TimeProvider>());
        failures.FailIdFor = user.Id;

        (await SubmitAsync()).Status.Should().Be(AuthenticatorRecoveryStatus.Unavailable);
        RecoveryEvents(log).Single(entry => entry.Contains("(recovery_unavailable)", StringComparison.Ordinal))
            .Should().Contain("for user unavailable;");
        scoped.GetLogs()["IdentityAuditCaptureUnavailable"].Should().Be(true);
    }

    [Theory]
    [DataInline]
    public async Task External_Challenges_Should_Leave_The_Approval_And_Replacement_Ticket_For_Password_SignIn(DrnTestContext context)
    {
        var adminCredentials = CredentialsProvider.GenerateCredentials();
        var clock = new MfaTestClock();
        var transport = Substitute.For<EmailTransport>();
        var app = await CreateApplicationAsync(context, adminCredentials.EmailAddress, clock, transport, Substitute.For<ILogger<SampleSignInManager>>());
        using var admin = app.CreateClient(new() { AllowAutoRedirect = false });
        using var seed = app.Services.CreateScope();
        var users = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var administrator = await PageTestHelper.CreateMfaUserAsync(users, adminCredentials);
        var (target, credentials, _) = await PageTestHelper.CreateMfaUserAsync(users);
        var login = new UserLoginInfo("External", target.Id, "External");
        (await users.AddLoginAsync(target, login)).Succeeded.Should().BeTrue();
        await PageTestHelper.SignInWithRecoveryCodeAsync(admin, users, administrator);
        var code = await IssueAsync(admin, transport, credentials.EmailAddress, clock, administrator);

        using var external = app.Services.CreateScope();
        var manager = external.ServiceProvider.GetRequiredService<SignInManager<SampleUser>>();
        manager.Context = new DefaultHttpContext { RequestServices = external.ServiceProvider };
        var challenge = await manager.ExternalLoginSignInAsync(login.LoginProvider, login.ProviderKey, isPersistent: false);
        challenge.RequiresTwoFactor.Should().BeTrue();
        var pending = (await manager.GetTwoFactorAuthenticationUserAsync())!;
        pending.Id.Should().Be(target.Id);
        var time = app.Services.GetRequiredService<TimeProvider>();
        await manager.SignInForMfaChallengeAsync(pending, time);

        // A separate scope must resolve the challenge from the issued two-factor cookie.
        using var resumed = app.Services.CreateScope();
        var browser = resumed.ServiceProvider.GetRequiredService<SignInManager<SampleUser>>();
        browser.Context = new DefaultHttpContext { RequestServices = resumed.ServiceProvider, User = manager.Context.User };
        browser.Context.Request.Headers.Cookie = string.Join("; ", manager.Context.Response.GetTypedHeaders().SetCookie
            .Select(cookie => $"{cookie.Name}={cookie.Value}"));
        (await browser.GetTwoFactorAuthenticationUserAsync())!.Id.Should().Be(target.Id);
        var inlineRecovery = external.ServiceProvider.GetRequiredService<AuthenticatorRecovery<SampleUser>>();
        var cookieRecovery = resumed.ServiceProvider.GetRequiredService<AuthenticatorRecovery<SampleUser>>();
        (await inlineRecovery.RedeemAsync(code)).Status.Should().Be(AuthenticatorRecoveryStatus.Rejected);
        (await cookieRecovery.RedeemAsync(code)).Status.Should().Be(AuthenticatorRecoveryStatus.Rejected);

        using var password = app.Services.CreateScope();
        var recovery = await BeginPasswordChallengeAsync(password.ServiceProvider, target.Id, credentials);
        var ready = await recovery.RedeemAsync(code);
        ready.Status.Should().Be(AuthenticatorRecoveryStatus.Ready);
        var proof = clock.Next(ready.SharedKey!);
        var ticket = ready.Ticket!;
        (await inlineRecovery.ReplaceAsync(ticket, proof)).Status.Should().Be(AuthenticatorRecoveryStatus.Rejected);
        (await cookieRecovery.ReplaceAsync(ticket, proof)).Status.Should().Be(AuthenticatorRecoveryStatus.Rejected);
        (await recovery.ReplaceAsync(ticket, proof)).Status.Should().Be(AuthenticatorRecoveryStatus.Replaced);
    }

    [Theory]
    [DataInline]
    public async Task Concurrent_Password_Challenges_Should_Redeem_One_Grant_And_Replace_Once(DrnTestContext context)
    {
        var redemption = new AttemptGate();
        var replacement = new AttemptGate();
        var adminCredentials = CredentialsProvider.GenerateCredentials();
        var clock = new MfaTestClock();
        var transport = Substitute.For<EmailTransport>();
        var app = await CreateApplicationAsync(context, adminCredentials.EmailAddress, clock, transport,
            Substitute.For<ILogger<SampleSignInManager>>(), gates: [redemption, replacement]);
        using var admin = app.CreateClient(new() { AllowAutoRedirect = false });
        using var seed = app.Services.CreateScope();
        var users = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var administrator = await PageTestHelper.CreateMfaUserAsync(users, adminCredentials);
        var (target, credentials, _) = await PageTestHelper.CreateMfaUserAsync(users);
        await PageTestHelper.SignInWithRecoveryCodeAsync(admin, users, administrator);
        var code = await IssueAsync(admin, transport, credentials.EmailAddress, clock, administrator);

        using var first = app.Services.CreateScope();
        using var second = app.Services.CreateScope();
        var left = await BeginPasswordChallengeAsync(first.ServiceProvider, target.Id, credentials);
        var right = await BeginPasswordChallengeAsync(second.ServiceProvider, target.Id, credentials);
        var redemptions = await redemption.CompeteAsync(() => left.RedeemAsync(code), () => right.RedeemAsync(code));
        redemptions.Select(result => result.Status).Should().Equal(
            AuthenticatorRecoveryStatus.Ready, AuthenticatorRecoveryStatus.Rejected);

        var winner = redemptions[0];
        var proof = clock.Next(winner.SharedKey!);
        var ticket = winner.Ticket!;
        var replacements = await replacement.CompeteAsync(
            () => left.ReplaceAsync(ticket, proof), () => right.ReplaceAsync(ticket, proof));
        // The first replacement rotates the security stamp while the second is waiting for the lock.
        replacements.Select(result => result.Status).Should().Equal(
            AuthenticatorRecoveryStatus.Replaced, AuthenticatorRecoveryStatus.Unavailable);

        using var verify = app.Services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = (await persisted.FindByIdAsync(target.Id))!;
        (await persisted.GetAuthenticatorKeyAsync(account) == winner.SharedKey).Should().BeTrue();
    }

    public enum Outcome { Rejected, Replaced, LockedOut, RetryAfterRollback, NoticeLookupFailed }

    [Theory]
    [DataInline(4, 0, Outcome.Replaced, "")]
    [DataInline(0, 0, Outcome.Replaced, " ")]
    [DataInline(0, 0, Outcome.Replaced, "-")]
    [DataInline(5, 0, Outcome.Rejected, "")]
    [DataInline(0, 10, Outcome.Rejected, "")]
    [DataInline(0, 0, Outcome.LockedOut, "")]
    [DataInline(0, 0, Outcome.RetryAfterRollback, "")]
    [DataInline(0, 0, Outcome.NoticeLookupFailed, "")]
    public async Task Administrator_Grant_Should_Allow_One_Replacement_Within_The_Attempt_Limit(
        DrnTestContext context, int wrongAttempts, int elapsedMinutes, Outcome outcome, string separator)
    {
        var adminCredentials = CredentialsProvider.GenerateCredentials();
        var clock = new MfaTestClock();
        var transport = Substitute.For<EmailTransport>();
        var log = Substitute.For<ILogger<SampleSignInManager>>();
        var fault = outcome == Outcome.RetryAfterRollback ? new ReplaySaveFailure() : null;
        var failures = outcome == Outcome.NoticeLookupFailed ? new LookupFailures() : null;
        var application = await CreateApplicationAsync(context, adminCredentials.EmailAddress, clock, transport, log, fault, failures);
        using var admin = application.CreateClient(new() { AllowAutoRedirect = false });
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var existing = application.CreateClient(new() { AllowAutoRedirect = false });
        using var seed = application.Services.CreateScope();
        var users = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var administrator = await PageTestHelper.CreateMfaUserAsync(users, adminCredentials);
        var (target, credentials, originalKey) = await PageTestHelper.CreateMfaUserAsync(users);
        (await users.GenerateNewTwoFactorRecoveryCodesAsync(target, 2))!.Should().HaveCount(2);
        var savedCodes = fault == null ? null : await users.GetAuthenticationTokenAsync(target,
            DrnProtectedUserStoreHelper.InternalLoginProvider, DrnProtectedUserStoreHelper.RecoveryCodesTokenName);
        var path = Get.Page.User.LoginWith2Fa;
        await BeginChallengeAsync(existing, credentials);
        using var signedIn = await PageTestHelper.PostFormAsync(existing, path, new()
        {
            ["Login2FaModel.TwoFactorCode"] = clock.Next(originalKey)
        });
        signedIn.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        using var denied = await existing.GetAsync(Get.Page.System.RecoverAuthenticator, TestContext.Current.CancellationToken);
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        denied.Headers.Location.Should().BeNull();
        await PageTestHelper.SignInWithRecoveryCodeAsync(admin, users, administrator);
        if (outcome == Outcome.LockedOut)
        {
            using var malformed = await PageTestHelper.PostFormAsync(admin, Get.Page.System.RecoverAuthenticator, new()
            {
                ["Email"] = credentials.EmailAddress, ["TwoFactorCode"] = "12345"
            });
            malformed.StatusCode.Should().Be(HttpStatusCode.OK);
            using var check = application.Services.CreateScope();
            var manager = check.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            (await manager.FindByIdAsync(administrator.User.Id))!.AccessFailedCount.Should().Be(1);
            transport.ReceivedCalls().Any(call => call.GetArguments() is [_, "Replace your authenticator", _]).Should().BeFalse();
        }
        var code = await IssueAsync(admin, transport, credentials.EmailAddress, clock, administrator);
        var events = RecoveryEvents(log);
        events.Any(entry => entry.Contains($"(recovery_administrator_verified) for user {administrator.User.Id};", StringComparison.Ordinal))
            .Should().BeTrue();
        events.Any(entry => entry.Contains($"(recovery_issued) for user {target.Id};", StringComparison.Ordinal))
            .Should().BeTrue();
        events.Any(entry => entry.Contains(code, StringComparison.Ordinal) || entry.Contains(credentials.EmailAddress, StringComparison.Ordinal))
            .Should().BeFalse();

        // Start a fresh challenge so expiry tests the approval independently of the sign-in cookie.
        var time = (TestTimeProvider)application.Services.GetRequiredService<TimeProvider>();
        time.Advance(TimeSpan.FromMinutes(elapsedMinutes));
        await BeginChallengeAsync(client, credentials);
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, path);
        if (wrongAttempts > 0)
        {
            // A full-length multibyte input must count as one failed attempt.
            var multibyte = new string('\u20AC', code.Length);
            ReplacementKey().IsMatch(await RedeemAsync(client, token, multibyte)).Should().BeFalse();
            var incorrect = string.Concat(code[0] == '0' ? "1" : "0", code.AsSpan(1));
            for (var i = 1; i < wrongAttempts; i++)
                ReplacementKey().IsMatch(await RedeemAsync(client, token, incorrect)).Should().BeFalse();
        }

        async Task<string> RedeemWithCompetingChallengeAsync()
        {
            using var other = application.Services.CreateScope();
            var manager = other.ServiceProvider.GetRequiredService<SignInManager<SampleUser>>();
            manager.Context = new DefaultHttpContext { RequestServices = other.ServiceProvider };
            var account = (await manager.UserManager.FindByIdAsync(target.Id))!;
            var login = await manager.PasswordSignInAsync(account, credentials.Password, isPersistent: false, lockoutOnFailure: true);
            login.RequiresTwoFactor.Should().BeTrue();
            await manager.SignInForMfaChallengeAsync(account, time);

            // Keep the unspent grant tracked while the browser exchanges it for the winning ticket.
            Task<string?> ReadGrantAsync() => manager.UserManager.GetAuthenticationTokenAsync(account,
                IdentityFactorTokens.Provider, IdentityFactorTokens.Recovery);
            var original = await ReadGrantAsync();
            string.IsNullOrEmpty(original).Should().BeFalse();
            var winner = await RedeemAsync(client, token, code);
            (await ReadGrantAsync() == original).Should().BeTrue();
            var recovery = other.ServiceProvider.GetRequiredService<AuthenticatorRecovery<SampleUser>>();
            var replay = await recovery.RedeemAsync(code);
            replay.Status.Should().Be(AuthenticatorRecoveryStatus.Rejected);
            (await ReadGrantAsync() == original).Should().BeFalse();
            return winner;
        }

        var html = outcome == Outcome.Replaced
            ? await RedeemWithCompetingChallengeAsync()
            : await RedeemAsync(client, token, code);
        ReplacementKey().IsMatch(html).Should().Be(outcome != Outcome.Rejected);
        var info = Get.Endpoint.User.Identity.ManagementController.GetInfo.RoutePattern!;
        async Task<string?> VerifyOriginalAccountAsync()
        {
            using var current = await existing.GetAsync(info, TestContext.Current.CancellationToken);
            current.StatusCode.Should().Be(HttpStatusCode.OK);
            using var check = application.Services.CreateScope();
            var manager = check.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var stored = (await manager.FindByIdAsync(target.Id))!;
            stored.TwoFactorEnabled.Should().BeTrue();
            stored.AccessFailedCount.Should().Be(0);
            (await manager.IsLockedOutAsync(stored)).Should().BeFalse();
            (stored.SecurityStamp == target.SecurityStamp).Should().BeTrue();
            (await manager.GetAuthenticatorKeyAsync(stored) == originalKey).Should().BeTrue();
            (await manager.CountRecoveryCodesAsync(stored)).Should().Be(2);
            if (fault == null) return null;
            string.IsNullOrEmpty(savedCodes).Should().BeFalse();
            var codes = await manager.GetAuthenticationTokenAsync(stored,
                DrnProtectedUserStoreHelper.InternalLoginProvider, DrnProtectedUserStoreHelper.RecoveryCodesTokenName);
            (codes == savedCodes).Should().BeTrue();
            return await manager.GetAuthenticationTokenAsync(stored, AuthenticatorReplay.Provider, AuthenticatorReplay.Name);
        }
        var originalMarker = await VerifyOriginalAccountAsync();
        if (outcome == Outcome.Rejected) return;

        ReplacementKey().IsMatch(await RedeemAsync(client, token, code)).Should().BeFalse();
        var key = ReplacementKey().Matches(html).Single().Groups["key"].Value;
        var ticket = RecoveryTicket().Matches(html).Single().Groups["ticket"].Value;
        if (outcome == Outcome.LockedOut)
        {
            using (var setup = application.Services.CreateScope())
            {
                var manager = setup.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
                var beforeFailure = (await manager.FindByIdAsync(target.Id))!;
                for (var i = 1; i < manager.Options.Lockout.MaxFailedAccessAttempts; i++)
                    (await manager.AccessFailedAsync(beforeFailure)).Succeeded.Should().BeTrue();
            }
            using var rejected = await PageTestHelper.PostFormAsync(client, path + "?handler=Replace", new()
            {
                ["RecoveryTicket"] = ticket, ["ReplacementCode"] = "123--456"
            }, RazorPageForm.ReadAntiforgeryToken(html));
            rejected.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            rejected.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Lockout);
            var options = application.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>();
            var cookies = SetCookieHeaderValue.ParseList(rejected.Headers.GetValues(HeaderNames.SetCookie).ToArray());
            foreach (var scheme in new[] { IdentityConstants.ApplicationScheme, IdentityConstants.TwoFactorUserIdScheme })
            {
                var name = options.Get(scheme).Cookie.Name;
                cookies.Any(cookie => cookie.Name.Value == name && cookie.Expires <= DateTimeOffset.UnixEpoch).Should().BeTrue();
            }
            using var check = application.Services.CreateScope();
            var managerAfter = check.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var locked = (await managerAfter.FindByIdAsync(target.Id))!;
            (await managerAfter.IsLockedOutAsync(locked)).Should().BeTrue();
            (await managerAfter.GetAuthenticatorKeyAsync(locked) == originalKey).Should().BeTrue();
            (await managerAfter.CountRecoveryCodesAsync(locked)).Should().Be(2);
            log.ReceivedCalls().Any(call => Equals(call.GetArguments().ElementAtOrDefault(1), HostingLogEvents.IdentityAccountLockedOut))
                .Should().BeTrue();
            return;
        }
        var proof = clock.Next(key);
        var notice = CaptureEmail(transport, credentials.EmailAddress, "Authenticator replaced");
        Task<HttpResponseMessage> ReplaceAsync(string page)
        {
            var form = RazorPageForm.ReadForm(page, "name=\"RecoveryTicket\"");
            var action = path + "?handler=Replace";
            var attributes = form.Attributes;
            attributes.Contains($"action=\"{action}\"", StringComparison.Ordinal).Should().BeTrue();
            attributes.Contains("method=\"post\"", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
            var body = form.Body;
            body.Contains("name=\"ReplacementCode\"", StringComparison.Ordinal).Should().BeTrue();
            return PageTestHelper.PostFormAsync(client, action, new()
            {
                ["RecoveryTicket"] = RecoveryTicket().Matches(body).Single().Groups["ticket"].Value,
                ["ReplacementCode"] = proof.Insert(3, separator)
            }, RazorPageForm.ReadAntiforgeryToken(body));
        }
        if (fault != null)
        {
            fault.Armed = true;
            using var failed = await ReplaceAsync(html);
            failed.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            failed.Headers.CacheControl!.NoStore.Should().BeTrue();
            html = await failed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            html.Contains("Enter a code from your new authenticator to try again.", StringComparison.Ordinal).Should().BeTrue();
            html.Contains("data:image/png;base64,", StringComparison.Ordinal).Should().BeFalse();
            html.Contains(key, StringComparison.Ordinal).Should().BeFalse();
            html.Contains($"value=\"{proof}\"", StringComparison.Ordinal).Should().BeFalse();
            fault.Interrupted.Should().BeTrue();
            originalMarker.Should().NotBeNullOrEmpty();
            (await VerifyOriginalAccountAsync() == originalMarker).Should().BeTrue();
            notice.IsCompleted.Should().BeFalse();
        }
        if (failures != null) failures.FailNotice = true;
        using var replaced = await ReplaceAsync(html);
        if (failures != null)
        {
            failures.FailNotice = false;
            failures.NoticeLookupFailed.Should().BeTrue();
        }
        replaced.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        replaced.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Login);
        using var revoked = await existing.GetAsync(info, TestContext.Current.CancellationToken);
        revoked.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await IdentityMailWorker.StopAndDrainAsync(application.Services, TestContext.Current.CancellationToken);
        transport.ReceivedCalls().Count(call => call.GetArguments() is [_, "Authenticator replaced", _]).Should().Be(failures == null ? 1 : 0);
        if (failures == null)
        {
            var notification = await notice.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            notification.Contains(key, StringComparison.Ordinal).Should().BeFalse();
            notification.Contains(ticket, StringComparison.Ordinal).Should().BeFalse();
        }
        RecoveryEvents(log).Any(entry => entry.Contains($"(authenticator_replaced) for user {target.Id};", StringComparison.Ordinal))
            .Should().BeTrue();

        using var verify = application.Services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = (await persisted.FindByIdAsync(target.Id))!;
        account.TwoFactorEnabled.Should().BeTrue();
        (account.SecurityStamp == target.SecurityStamp).Should().BeFalse();
        (await persisted.GetAuthenticatorKeyAsync(account) == key).Should().BeTrue();
        (await persisted.CountRecoveryCodesAsync(account)).Should().Be(0);
        var provider = persisted.Options.Tokens.AuthenticatorTokenProvider;
        (await persisted.VerifyTwoFactorTokenAsync(account, provider, proof)).Should().BeFalse();
        (await persisted.VerifyTwoFactorTokenAsync(account, provider, clock.Next(key))).Should().BeTrue();
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Failed_Approval_Delivery_Should_Be_Audited_And_Superseded_By_The_Next_Approval(
        DrnTestContext context, bool cancel)
    {
        var adminCredentials = CredentialsProvider.GenerateCredentials();
        var clock = new MfaTestClock();
        var transport = Substitute.For<EmailTransport>();
        var log = Substitute.For<ILogger<SampleSignInManager>>();
        var application = await CreateApplicationAsync(context, adminCredentials.EmailAddress, clock, transport, log);
        using var admin = application.CreateClient(new() { AllowAutoRedirect = false });
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var seed = application.Services.CreateScope();
        var users = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var administrator = await PageTestHelper.CreateMfaUserAsync(users, adminCredentials);
        var (target, credentials, _) = await PageTestHelper.CreateMfaUserAsync(users);
        await PageTestHelper.SignInWithRecoveryCodeAsync(admin, users, administrator);

        var email = credentials.EmailAddress;
        using var abort = new CancellationTokenSource();
        var codes = new List<string>();
        transport.SendEmailAsync(email, "Replace your authenticator", Arg.Any<string>()).Returns(call =>
        {
            var message = call.ArgAt<string>(2);
            codes.Add(GrantCode().Matches(message).Single().Groups["code"].Value);
            if (codes.Count > 1) return Task.CompletedTask;
            if (!cancel) return Task.FromException(new InvalidOperationException(email + message));
            // Cancel only after the grant commits and the transport receives the message.
            abort.Cancel();
            return Task.FromException(new OperationCanceledException(message, new InvalidOperationException(email), abort.Token));
        });

        using (var request = application.Services.CreateScope())
        {
            var services = request.ServiceProvider;
            var manager = services.GetRequiredService<SignInManager<SampleUser>>();
            var actor = (await manager.UserManager.FindByIdAsync(administrator.User.Id))!;
            var principal = await manager.CreateUserPrincipalAsync(actor);
            ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim("amr", "mfa"));
            manager.Context = new DefaultHttpContext { RequestServices = services, User = principal, RequestAborted = abort.Token };
            var recovery = services.GetRequiredService<AuthenticatorRecovery<SampleUser>>();
            var proof = clock.Next(administrator.AuthenticatorKey);
            if (cancel)
            {
                Func<Task> issue = () => recovery.IssueAsync(email, proof);
                var error = (await issue.Should().ThrowAsync<OperationCanceledException>()).Which;
                error.CancellationToken.Should().Be(abort.Token);
                error.InnerException.Should().BeNull();
                var details = error.ToString();
                details.Contains(codes.Single(), StringComparison.Ordinal).Should().BeFalse();
                details.Contains(email, StringComparison.Ordinal).Should().BeFalse();
            }
            else
                (await recovery.IssueAsync(email, proof)).Should().Be(AuthenticatorRecoveryStatus.Unavailable);
        }

        var first = codes.Single();
        var events = RecoveryEvents(log);
        var reason = cancel ? "recovery_delivery_canceled" : "recovery_delivery_failed";
        events.Any(entry => entry.Contains($"({reason}) for user {target.Id};", StringComparison.Ordinal)).Should().BeTrue();
        events.Any(entry => entry.Contains(first, StringComparison.Ordinal) || entry.Contains(email, StringComparison.Ordinal))
            .Should().BeFalse();
        using (var check = application.Services.CreateScope())
        {
            var stored = check.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var account = (await stored.FindByIdAsync(target.Id))!;
            var grant = await stored.GetAuthenticationTokenAsync(account, IdentityFactorTokens.Provider, IdentityFactorTokens.Recovery);
            string.IsNullOrEmpty(grant).Should().BeFalse();
        }

        using var retry = await PageTestHelper.PostFormAsync(admin, Get.Page.System.RecoverAuthenticator, new()
        {
            ["Email"] = email, ["TwoFactorCode"] = clock.Next(administrator.AuthenticatorKey)
        });
        retry.StatusCode.Should().Be(HttpStatusCode.OK);
        codes.Count.Should().Be(2);
        await BeginChallengeAsync(client, credentials);
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.LoginWith2Fa);
        ReplacementKey().IsMatch(await RedeemAsync(client, token, first)).Should().BeFalse();
        ReplacementKey().IsMatch(await RedeemAsync(client, token, codes[1])).Should().BeTrue();
    }

    private static string[] RecoveryEvents(ILogger<SampleSignInManager> log) =>
        log.ReceivedCalls().Select(call => call.GetArguments())
            .Where(args => args.Length == 5 && Equals(args[1], HostingLogEvents.IdentityRecovery))
            .Select(args => $"{args[2]}{args[3]}").ToArray();

    private static async Task<string> RedeemAsync(HttpClient client, string token, string submitted)
    {
        using var response = await PageTestHelper.PostFormAsync(client, Get.Page.User.LoginWith2Fa + "?handler=Recover",
            new() { ["RecoveryCode"] = submitted }, token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.Contains(submitted, StringComparison.Ordinal).Should().BeFalse();
        return body;
    }

    private static async Task<AuthenticatorRecovery<SampleUser>> BeginPasswordChallengeAsync(IServiceProvider services,
        string userId, TestUserCredentials credentials)
    {
        var signIn = services.GetRequiredService<SignInManager<SampleUser>>();
        signIn.Context = new DefaultHttpContext { RequestServices = services };
        var account = (await signIn.UserManager.FindByIdAsync(userId))!;
        (await signIn.PasswordSignInAsync(account, credentials.Password, false, true)).RequiresTwoFactor.Should().BeTrue();
        await signIn.SignInForMfaChallengeAsync(account, services.GetRequiredService<TimeProvider>());
        return services.GetRequiredService<AuthenticatorRecovery<SampleUser>>();
    }

    private static async Task BeginChallengeAsync(HttpClient client, TestUserCredentials credentials)
    {
        using var login = await PageTestHelper.PostFormAsync(client, Get.Page.User.Login, new()
        {
            ["Input.Email"] = credentials.EmailAddress, ["Input.Password"] = credentials.Password
        });
        login.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        login.Headers.Location!.OriginalString.Should().StartWith(Get.Page.User.LoginWith2Fa);
    }

    private static Task<string> CaptureEmail(EmailTransport transport, string email, string subject)
    {
        var delivered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.SendEmailAsync(email, subject, Arg.Any<string>()).Returns(call =>
        {
            delivered.TrySetResult(call.ArgAt<string>(2));
            return Task.CompletedTask;
        });
        return delivered.Task;
    }

    private static async Task<string> IssueAsync(HttpClient admin, EmailTransport transport, string email,
        MfaTestClock clock, PageTestHelper.MfaUser administrator)
    {
        var path = Get.Page.System.RecoverAuthenticator;
        using var approval = await admin.GetAsync(path, TestContext.Current.CancellationToken);
        approval.StatusCode.Should().Be(HttpStatusCode.OK);
        approval.Headers.CacheControl!.NoStore.Should().BeTrue();
        var page = await approval.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var token = RazorPageForm.ReadAntiforgeryToken(RazorPageForm.ReadForm(page, "name=\"TwoFactorCode\"").Body);
        var delivered = CaptureEmail(transport, email, "Replace your authenticator");
        var self = await SubmitAsync(administrator.Credentials.EmailAddress, clock.Next(administrator.AuthenticatorKey));
        self.Contains("try again with a fresh authenticator code", StringComparison.Ordinal).Should().BeTrue();

        var proof = clock.Next(administrator.AuthenticatorKey);
        var html = await SubmitAsync(email, proof);
        html.Contains("We sent a single-use code", StringComparison.Ordinal).Should().BeTrue();
        var message = await delivered.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var code = GrantCode().Matches(message).Single().Groups["code"].Value;
        html.Contains(code, StringComparison.Ordinal).Should().BeFalse();

        var replay = await SubmitAsync(email, proof);
        replay.Contains("try again with a fresh authenticator code", StringComparison.Ordinal).Should().BeTrue();
        transport.ReceivedCalls().Count(call => call.GetArguments() is [_, "Replace your authenticator", _]).Should().Be(1);
        return code;

        async Task<string> SubmitAsync(string targetEmail, string twoFactorCode)
        {
            using var response = await PageTestHelper.PostFormAsync(admin, path, new()
            {
                ["Email"] = targetEmail, ["TwoFactorCode"] = twoFactorCode
            }, token);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        }
    }

    [GeneratedRegex("""<code>(?<code>[A-F0-9]{32})</code>""", RegexOptions.None, 1000)]
    private static partial Regex GrantCode();

    [GeneratedRegex("""<code id="replacement-key">(?<key>[A-Z2-7]+)</code>""", RegexOptions.None, 1000)]
    private static partial Regex ReplacementKey();

    [GeneratedRegex("""<input\b(?=[^>]*\bname="RecoveryTicket")[^>]*\bvalue="(?<ticket>[^"]+)"[^>]*>""", RegexOptions.None, 1000)]
    private static partial Regex RecoveryTicket();
}
