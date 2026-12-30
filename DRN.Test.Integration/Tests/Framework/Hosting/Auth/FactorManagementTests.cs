using System.Data.Common;
using System.Security.Claims;
using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Logging;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using DRN.Test.Utils.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Controllers.User;
using Sample.Hosted.Pages.User.Management;
using Sample.Infra.Databases.SampleIdentity;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public partial class FactorManagementTests
{
    [Theory]
    [DataInline("disable", false)]
    [DataInline("reset", false)]
    [DataInline("enroll", false)]
    [DataInline("enroll", true)]
    [DataInline("initial-codes", false)]
    [DataInline("initial-codes", true)]
    public async Task Failed_Factor_Write_After_Save_Should_Roll_Back_The_Entire_Attempt(
        DrnTestContext context, string operation, bool browser)
    {
        var services = await CreateServicesAsync(context);
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider;
        var users = provider.GetRequiredService<UserManager<SampleUser>>();
        var database = provider.GetRequiredService<SampleIdentityContext>();
        var store = (InterruptibleStore)provider.GetRequiredService<IUserStore<SampleUser>>();
        var enrolled = operation is "disable" or "reset";
        var (user, key) = await CreateSetupUserAsync(users);
        string? saved = null;
        if (enrolled)
        {
            (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();
            saved = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        }
        (await users.AccessFailedAsync(user)).Succeeded.Should().BeTrue();
        var stamp = user.SecurityStamp;
        var version = user.ConcurrencyStamp;
        var controller = await CreateControllerAsync(provider, user);
        var log = provider.GetRequiredService<IScopedLog>();
        controller.HttpContext.Features.Set(log);
        var codesStaged = false;
        var failedAfterSave = false;
        store.AfterCodes = () => codesStaged = true;
        void FailAfterSave(object? sender, SavedChangesEventArgs args)
        {
            if (user.TwoFactorEnabled == enrolled || operation == "initial-codes" && !codesStaged) return;
            failedAfterSave = true;
            throw new DbUpdateConcurrencyException("Factor update failed after save.");
        }

        var proof = CurrentCode(services, key);
        database.SavedChanges += FailAfterSave;
        if (browser)
        {
            var page = CreateEnrollmentPage(controller, proof);
            (await page.OnPostVerifyAsync()).Should().BeOfType<PageResult>();
            page.ModelState.IsValid.Should().BeFalse();
            page.SetupCompleted.Should().BeFalse();
            page.HasRecoveryCodes.Should().BeFalse();
        }
        else
        {
            var request = new TwoFactorRequest
            {
                Enable = operation == "reset" ? null : !enrolled,
                ResetSharedKey = operation == "reset", TwoFactorCode = proof, ForgetMachine = true
            };
            var result = await controller.TwoFactorAuth(request);
            if (operation == "initial-codes")
                AssertUnavailable(result);
            else
                result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors
                    .Should().ContainKey(users.ErrorDescriber.ConcurrencyFailure().Code);
        }
        database.SavedChanges -= FailAfterSave;
        failedAfterSave.Should().BeTrue();
        controller.User.Identity!.IsAuthenticated.Should().BeTrue();
        controller.Response.Headers.SetCookie.ToString().Should().BeEmpty();
        log.EventId.Should().Be(HostingLogEvents.IdentityFactorChanged.Id);
        log.EventOutcome.Should().Be("failed");
        log.EventReason.Should().Be(operation switch
        {
            "initial-codes" => "authenticator_verification_unavailable",
            "enroll" => "authenticator_enrollment_write_failed",
            _ => "authenticator_removal_write_failed"
        });
        (await database.SaveChangesAsync()).Should().Be(0);

        using var verify = services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = (await persisted.FindByIdAsync(user.Id))!;
        account.TwoFactorEnabled.Should().Be(enrolled);
        account.SecurityStamp.Should().Be(stamp);
        account.ConcurrencyStamp.Should().Be(version);
        account.AccessFailedCount.Should().Be(1);
        ((await persisted.GetAuthenticatorKeyAsync(account)) == key).Should().BeTrue();
        (await persisted.GetAuthenticationTokenAsync(account, AuthenticatorReplay.Provider, AuthenticatorReplay.Name)).Should().BeNull();
        (await persisted.CountRecoveryCodesAsync(account)).Should().Be(enrolled ? 1 : 0);
        if (saved != null) (await persisted.RedeemTwoFactorRecoveryCodeAsync(account, saved)).Succeeded.Should().BeTrue();
    }

    [Theory]
    [DataInline("after-key")]
    [DataInline("cancel-after-codes")]
    [DataInline("before-save")]
    public async Task Interrupted_Removal_Should_Keep_The_Enrolled_Factor_And_Codes(DrnTestContext context, string interruption)
    {
        var services = await CreateServicesAsync(context);
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, _, key) = await PageTestHelper.CreateMfaUserAsync(users);
        var codes = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 2))!.ToArray();
        var stamp = user.SecurityStamp;
        using var cancellation = new CancellationTokenSource();
        var controller = await CreateControllerAsync(scope.ServiceProvider, user, cancellation.Token);
        var store = (InterruptibleStore)scope.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>();
        var database = scope.ServiceProvider.GetRequiredService<SampleIdentityContext>();
        var interrupted = false;
        void Interrupt()
        {
            interrupted = true;
            FailWrite();
        }
        void InterruptSave(object? sender, Microsoft.EntityFrameworkCore.SavingChangesEventArgs args)
        {
            if (!user.TwoFactorEnabled) Interrupt();
        }
        if (interruption == "after-key")
            store.AfterKey = Interrupt;
        else if (interruption == "cancel-after-codes")
            store.AfterCodes = cancellation.Cancel;
        else
            database.SavingChanges += InterruptSave;

        var request = new TwoFactorRequest { Enable = false, TwoFactorCode = CurrentCode(services, key) };
        if (interruption == "cancel-after-codes")
        {
            Func<Task> remove = () => controller.TwoFactorAuth(request);
            await remove.Should().ThrowAsync<OperationCanceledException>();
            cancellation.IsCancellationRequested.Should().BeTrue();
        }
        else
        {
            AssertUnavailable(await controller.TwoFactorAuth(request));
            interrupted.Should().BeTrue();
        }

        database.SavingChanges -= InterruptSave;
        (await database.SaveChangesAsync(CancellationToken.None)).Should().Be(0);
        using var verify = services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = (await persisted.FindByIdAsync(user.Id))!;
        account.TwoFactorEnabled.Should().BeTrue();
        account.SecurityStamp.Should().Be(stamp);
        (await persisted.GetAuthenticatorKeyAsync(account)).Should().Be(key);
        (await persisted.CountRecoveryCodesAsync(account)).Should().Be(codes.Length);
        foreach (var code in codes)
            (await persisted.RedeemTwoFactorRecoveryCodeAsync(account, code)).Succeeded.Should().BeTrue();
    }

    [Theory]
    [DataInline]
    public async Task Stale_Setup_Scope_Cannot_Read_The_Key_After_Enrollment(DrnTestContext context)
    {
        var services = await CreateServicesAsync(context);
        using var setup = services.CreateScope();
        var users = setup.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, _) = await CreateSetupUserAsync(users);
        var stale = await CreateControllerAsync(setup.ServiceProvider, user);
        using var enrollment = services.CreateScope();
        var manager = enrollment.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var current = (await manager.FindByIdAsync(user.Id))!;
        var key = (await manager.GetAuthenticatorKeyAsync(current))!;
        var controller = await CreateControllerAsync(enrollment.ServiceProvider, current);
        var enabled = await controller.TwoFactorAuth(new TwoFactorRequest { Enable = true, TwoFactorCode = CurrentCode(services, key) });
        enabled.Should().BeOfType<Ok<TwoFactorResponse>>();
        AssertUnavailable(await stale.TwoFactorAuth(new TwoFactorRequest()));
    }

    private static TestTimeProvider CreateClock() => new(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));

    private static string CurrentCode(IServiceProvider services, string key) =>
        TotpUtils.GenerateTotpCode(key, services.GetRequiredService<TimeProvider>().GetUtcNow());

    private static async Task<(SampleUser User, string Key)> CreateSetupUserAsync(UserManager<SampleUser> users)
    {
        var credentials = CredentialsProvider.GenerateCredentials();
        var user = await PageTestHelper.CreateConfirmedUserAsync(users, credentials.EmailAddress, credentials.Password);
        (await users.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
        return (user, (await users.GetAuthenticatorKeyAsync(user))!);
    }

    private static EnableAuthenticator CreateEnrollmentPage(SampleIdentityManagementController controller, string proof)
    {
        var page = ActivatorUtilities.CreateInstance<EnableAuthenticator>(controller.HttpContext.RequestServices);
        page.PageContext = new PageContext { HttpContext = controller.HttpContext };
        page.QrCodeVerify = new QrCodeVerifyModel { Code = proof };
        return page;
    }

    private static Task<IServiceProvider> CreateServicesAsync(DrnTestContext context) =>
        CreateFactorServicesAsync(context, CreateClock(), roleless: false, interruptible: true);

    private static async Task<IServiceProvider> CreateFactorServicesAsync(DrnTestContext context, TestTimeProvider clock,
        bool roleless, bool interruptible = false, AttemptGate? gate = null)
    {
        var app = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            PageTestHelper.AddStubEmailTransport(services);
            services.AddSingleton<TimeProvider>(clock);
            gate?.Register(services);
            if (interruptible)
                services.Replace(ServiceDescriptor.Scoped<IUserStore<SampleUser>, InterruptibleStore>());
            else if (roleless)
                services.Replace(ServiceDescriptor.Scoped<IUserStore<SampleUser>,
                    DrnProtectedUserOnlyStore<SampleUser, SampleIdentityContext, string>>());
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        return app.Services;
    }

    private static async Task<SampleIdentityManagementController> CreateControllerAsync(IServiceProvider services, SampleUser user,
        CancellationToken cancellationToken = default)
    {
        var signIn = services.GetRequiredService<SignInManager<SampleUser>>();
        var principal = await signIn.CreateUserPrincipalAsync(user);
        var proof = user.TwoFactorEnabled
            ? new Claim("amr", "mfa")
            : new Claim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaSetupRequired);
        ((ClaimsIdentity)principal.Identity!).AddClaim(proof);
        signIn.Context = new DefaultHttpContext { RequestServices = services, User = principal, RequestAborted = cancellationToken };
        return new SampleIdentityManagementController { ControllerContext = new ControllerContext { HttpContext = signIn.Context } };
    }

    private static void AssertUnavailable(IResult result) =>
        result.Should().BeOfType<StatusCodeHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);

    private static void FailWrite() => throw new InvalidOperationException("Interrupted factor write.");

    private sealed class TransactionTimeouts : DbTransactionInterceptor
    {
        internal bool BeforeStart { get; set; }
        internal bool AfterCommit { get; set; }

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (!BeforeStart) return new(result);
            BeforeStart = false;
            throw new TimeoutException("Transaction setup timed out.");
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (!AfterCommit) return Task.CompletedTask;
            AfterCommit = false;
            throw new TimeoutException("Commit acknowledgement was lost.");
        }
    }

    private sealed class InterruptibleStore(SampleIdentityContext context, IIdentityMfaSecretProtector protector)
        : DrnProtectedUserStore<SampleUser, IdentityRole, SampleIdentityContext, string>(context, protector)
    {
        internal Action? AfterKey { get; set; }
        internal Action? AfterCodes { get; set; }
        internal Func<Task>? BeforeCountAsync { get; set; }
        internal Func<Task>? AfterCodesAsync { get; set; }

        public override async Task<int> CountCodesAsync(SampleUser user, CancellationToken cancellationToken)
        {
            if (BeforeCountAsync != null) await BeforeCountAsync();
            return await base.CountCodesAsync(user, cancellationToken);
        }

        public override async Task SetAuthenticatorKeyAsync(SampleUser user, string key, CancellationToken cancellationToken)
        {
            await base.SetAuthenticatorKeyAsync(user, key, cancellationToken);
            AfterKey?.Invoke();
        }

        public override async Task ReplaceCodesAsync(SampleUser user, IEnumerable<string> recoveryCodes, CancellationToken cancellationToken)
        {
            await base.ReplaceCodesAsync(user, recoveryCodes, cancellationToken);
            AfterCodes?.Invoke();
            if (AfterCodesAsync != null) await AfterCodesAsync();
        }
    }
}
