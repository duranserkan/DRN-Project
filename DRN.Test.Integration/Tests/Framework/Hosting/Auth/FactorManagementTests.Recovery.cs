using System.Security.Claims;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Logging;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Sample.Domain.SampleIdentity.Users;
using Sample.Infra.Databases.SampleIdentity;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public partial class FactorManagementTests
{
    [Theory]
    [DataInline]
    public async Task Recovery_Approval_Without_Stored_Roles_Should_Leave_The_Administrator_Code_Unused(DrnTestContext context)
    {
        var services = await CreateFactorServicesAsync(context, CreateClock(), roleless: true);
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider;
        var users = provider.GetRequiredService<UserManager<SampleUser>>();
        users.SupportsUserRole.Should().BeFalse();
        var (admin, _, key) = await PageTestHelper.CreateMfaUserAsync(users);
        var controller = await CreateControllerAsync(provider, admin);
        var identity = (ClaimsIdentity)controller.User.Identity!;
        identity.AddClaim(new Claim(identity.RoleClaimType, UserRoles.SystemAdmin));
        controller.User.IsInRole(UserRoles.SystemAdmin).Should().BeTrue();

        var proof = CurrentCode(services, key);
        var recovery = provider.GetRequiredService<AuthenticatorRecovery<SampleUser>>();
        (await recovery.IssueAsync("target@example.test", proof)).Should().Be(AuthenticatorRecoveryStatus.Unavailable);

        using var check = services.CreateScope();
        var persisted = check.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var actor = (await persisted.FindByIdAsync(admin.Id))!;
        (await persisted.VerifyTwoFactorTokenAsync(actor, persisted.Options.Tokens.AuthenticatorTokenProvider, proof)).Should().BeTrue();
    }

    [Theory]
    [DataInline]
    public async Task Recovery_Approval_Should_Recheck_The_Role_Without_Counting_Recovery_Codes(DrnTestContext context)
    {
        var services = await CreateServicesAsync(context);
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider;
        var users = provider.GetRequiredService<UserManager<SampleUser>>();
        var (actor, _, key) = await PageTestHelper.CreateMfaUserAsync(users);
        var target = await PageTestHelper.CreateMfaUserAsync(users);
        var controller = await CreateControllerAsync(provider, actor);
        var identity = (ClaimsIdentity)controller.User.Identity!;
        identity.AddClaim(new Claim(identity.RoleClaimType, UserRoles.SystemAdmin));
        controller.User.IsInRole(UserRoles.SystemAdmin).Should().BeTrue();
        (await users.IsInRoleAsync(actor, UserRoles.SystemAdmin)).Should().BeFalse();
        var store = (InterruptibleStore)provider.GetRequiredService<IUserStore<SampleUser>>();
        store.BeforeCountAsync = () => throw new InvalidOperationException("Approval must not count recovery codes.");

        var proof = CurrentCode(services, key);
        var recovery = provider.GetRequiredService<AuthenticatorRecovery<SampleUser>>();
        (await recovery.IssueAsync(target.Credentials.EmailAddress, proof)).Should().Be(AuthenticatorRecoveryStatus.Rejected);
        await AssertAuthenticatorProofSpentAsync(services, actor.Id, proof);
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Retrying_Store_Should_Retry_Transaction_Setup_And_Never_Repeat_A_Committed_Decision(
        DrnTestContext context, bool loseAcknowledgement)
    {
        var faults = new TransactionTimeouts();
        var clock = CreateClock();
        var app = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.ConfigureDbContext<SampleIdentityContext>(options =>
                options.UseNpgsql(postgres => postgres.EnableRetryOnFailure(1)).AddInterceptors(faults));
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var scope = app.Services.CreateScope();
        var services = scope.ServiceProvider;
        var database = services.GetRequiredService<SampleIdentityContext>();
        database.Database.CreateExecutionStrategy().RetriesOnFailure.Should().BeTrue();
        var signIn = services.GetRequiredService<SignInManager<SampleUser>>();
        signIn.Context = new DefaultHttpContext { RequestServices = services };
        var (user, credentials, key) = await PageTestHelper.CreateMfaUserAsync(signIn.UserManager);

        faults.BeforeStart = true;
        var password = await signIn.PasswordSignInAsync(user, credentials.Password, false, true);
        faults.BeforeStart.Should().BeFalse();
        password.RequiresTwoFactor.Should().BeTrue();

        var log = services.GetRequiredService<IScopedLog>();
        signIn.Context.Features.Set(log);
        var proof = TotpUtils.GenerateTotpCode(key, clock.UtcNow);
        var options = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>();
        var application = options.Get(IdentityConstants.ApplicationScheme).Cookie.Name;
        var challenge = options.Get(IdentityConstants.TwoFactorUserIdScheme).Cookie.Name;
        var response = signIn.Context.Response;
        var previous = response.GetTypedHeaders().SetCookie.Count(cookie => cookie.Name.Value == application);
        faults.AfterCommit = loseAcknowledgement;
        var result = await signIn.TwoFactorAuthenticatorSignInAsync(proof, false, false);
        faults.AfterCommit.Should().BeFalse();
        result.Succeeded.Should().Be(!loseAcknowledgement);
        signIn.Context.User.Identity!.IsAuthenticated.Should().Be(!loseAcknowledgement);
        var cookies = response.GetTypedHeaders().SetCookie;
        var issued = cookies.Where(cookie => cookie.Name.Value == application).Skip(previous);
        issued.Any(cookie => cookie.Value.Length > 0).Should().Be(!loseAcknowledgement);
        cookies.Any(cookie => cookie.Name.Value == challenge && cookie.Value.Length == 0).Should().Be(!loseAcknowledgement);
        if (loseAcknowledgement) log.EventReason.Should().Be("verification_unavailable");

        await AssertAuthenticatorProofSpentAsync(app.Services, user.Id, proof);
    }

    private static async Task AssertAuthenticatorProofSpentAsync(IServiceProvider services, string userId, string proof)
    {
        using var verify = services.CreateScope();
        var users = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = (await users.FindByIdAsync(userId))!;
        account.AccessFailedCount.Should().Be(0);
        (await users.GetAuthenticationTokenAsync(account, AuthenticatorReplay.Provider, AuthenticatorReplay.Name)).Should().NotBeNullOrEmpty();
        (await users.VerifyTwoFactorTokenAsync(account, users.Options.Tokens.AuthenticatorTokenProvider, proof)).Should().BeFalse();
        account.AccessFailedCount.Should().Be(1);
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Recovery_SignIn_Should_Roll_Back_A_Failed_Identity_Update_Without_Charging_A_Guess(
        DrnTestContext context, bool duringReset)
    {
        var services = await CreateServicesAsync(context);
        using var scope = services.CreateScope();
        var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<SampleUser>>();
        signIn.Context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var users = signIn.UserManager;
        var (user, credentials, _) = await PageTestHelper.CreateMfaUserAsync(users);
        var saved = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        (await users.AccessFailedAsync(user)).Succeeded.Should().BeTrue();
        (await signIn.PasswordSignInAsync(user, credentials.Password, false, true)).RequiresTwoFactor.Should().BeTrue();

        var database = scope.ServiceProvider.GetRequiredService<SampleIdentityContext>();
        var log = scope.ServiceProvider.GetRequiredService<IScopedLog>();
        signIn.Context.Features.Set(log);
        var saves = 0;
        void FailUpdate(object? sender, SavedChangesEventArgs args)
        {
            // Identity converts this exception into a failed IdentityResult.
            saves++;
            if (saves == (duringReset ? 2 : 1)) throw new DbUpdateConcurrencyException("Recovery update conflict.");
        }
        database.SavedChanges += FailUpdate;
        var result = await signIn.TwoFactorRecoveryCodeSignInAsync(saved);
        database.SavedChanges -= FailUpdate;

        saves.Should().Be(duringReset ? 2 : 1);
        result.Succeeded.Should().BeFalse();
        result.IsLockedOut.Should().BeFalse();
        log.EventReason.Should().Be("verification_unavailable");
        (await database.SaveChangesAsync()).Should().Be(0);
        using var verify = services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = (await persisted.FindByIdAsync(user.Id))!;
        account.AccessFailedCount.Should().Be(1);
        account.LockoutEnd.Should().BeNull();
        (await persisted.RedeemTwoFactorRecoveryCodeAsync(account, saved)).Succeeded.Should().BeTrue();
    }

    [Theory]
    [DataInline(false, false, "staged")]
    [DataInline(true, false, "staged")]
    [DataInline(false, true, "staged")]
    [DataInline(true, true, "staged")]
    [DataInline(true, true, "cancel")]
    [DataInline(true, false, "saved")]
    [DataInline(true, true, "saved")]
    [DataInline(true, false, "conflict")]
    public async Task Recovery_Code_Failure_Should_Keep_Enrollment_And_Previous_Codes(
        DrnTestContext context, bool regenerate, bool browser, string fault)
    {
        var services = await CreateServicesAsync(context);
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, key) = await CreateSetupUserAsync(users);
        string? previousCode = null;
        if (regenerate)
        {
            (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();
            previousCode = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        }
        var stamp = user.SecurityStamp;
        var controller = await CreateControllerAsync(scope.ServiceProvider, user);
        var log = scope.ServiceProvider.GetRequiredService<IScopedLog>();
        controller.HttpContext.Features.Set(log);
        var database = scope.ServiceProvider.GetRequiredService<SampleIdentityContext>();
        var store = (InterruptibleStore)scope.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>();
        var codesStaged = false;
        var codesSaved = false;
        store.AfterCodes = () =>
        {
            codesStaged = true;
            if (fault == "cancel") throw new OperationCanceledException();
            if (fault == "staged") FailWrite();
        };
        void FailAfterSave(object? sender, SavedChangesEventArgs args)
        {
            if (!codesStaged) return;
            codesSaved = true;
            if (fault == "conflict") throw new DbUpdateConcurrencyException("Recovery replacement conflict.");
            FailWrite();
        }
        var proof = CurrentCode(services, key);
        database.SavedChanges += FailAfterSave;
        if (browser)
        {
            var page = CreateEnrollmentPage(controller, proof);
            if (fault == "cancel")
            {
                Func<Task> submit = () => page.OnPostVerifyAsync();
                await submit.Should().ThrowAsync<OperationCanceledException>();
            }
            else
            {
                (await page.OnPostVerifyAsync()).Should().BeOfType<PageResult>();
                page.SetupCompleted.Should().Be(!regenerate);
                page.HasRecoveryCodes.Should().BeFalse();
                page.ModelState.IsValid.Should().Be(!regenerate);
                controller.User.Identity!.IsAuthenticated.Should().Be(regenerate);
            }
        }
        else
        {
            var request = regenerate
                ? new TwoFactorRequest { ResetRecoveryCodes = true, TwoFactorCode = proof }
                : new TwoFactorRequest { Enable = true, TwoFactorCode = proof };
            var result = await controller.TwoFactorAuth(request);
            if (regenerate)
                result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey("RecoveryCodeGenerationFailed");
            else
            {
                var response = result.Should().BeOfType<Ok<TwoFactorResponse>>().Which.Value!;
                response.IsTwoFactorEnabled.Should().BeTrue();
                response.RecoveryCodes.Should().BeNull();
                response.RecoveryCodesLeft.Should().Be(0);
            }
        }
        database.SavedChanges -= FailAfterSave;
        codesStaged.Should().BeTrue();
        codesSaved.Should().Be(fault is "saved" or "conflict");
        if (regenerate && fault != "cancel") log.EventReason.Should().Be("recovery_codes_generation_failed");
        (await database.SaveChangesAsync()).Should().Be(0);
        using var verify = services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = (await persisted.FindByIdAsync(user.Id))!;
        account.TwoFactorEnabled.Should().BeTrue();
        (account.SecurityStamp != stamp).Should().Be(!regenerate);
        (await persisted.GetAuthenticatorKeyAsync(account)).Should().Be(key);
        (await persisted.CountRecoveryCodesAsync(account)).Should().Be(regenerate ? 1 : 0);
        if (previousCode != null)
        {
            (await persisted.GetAuthenticationTokenAsync(account, AuthenticatorReplay.Provider, AuthenticatorReplay.Name)).Should().BeNull();
            (await persisted.RedeemTwoFactorRecoveryCodeAsync(account, previousCode)).Succeeded.Should().BeTrue();
        }
    }

    [Theory]
    [DataInline(false, false)]
    [DataInline(false, true)]
    [DataInline(true, false)]
    [DataInline(true, true)]
    public async Task Aborted_Recovery_Statement_Should_Roll_Back_Enrollment_Without_Reporting_Success(
        DrnTestContext context, bool browser, bool duringGeneration)
    {
        var services = await CreateServicesAsync(context);
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, key) = await CreateSetupUserAsync(users);
        var previous = duringGeneration ? null : (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        var stamp = user.SecurityStamp;
        var controller = await CreateControllerAsync(scope.ServiceProvider, user);
        var database = scope.ServiceProvider.GetRequiredService<SampleIdentityContext>();
        var store = (InterruptibleStore)scope.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>();
        var log = scope.ServiceProvider.GetRequiredService<IScopedLog>();
        controller.HttpContext.Features.Set(log);
        var aborted = false;
        async Task AbortStatementAsync()
        {
            try
            {
                // A real server error leaves the transaction aborted until rollback.
                await database.Database.ExecuteSqlRawAsync("SELECT 1 / 0", TestContext.Current.CancellationToken);
            }
            catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.DivisionByZero)
            {
                aborted = database.Database.CurrentTransaction != null && user.TwoFactorEnabled;
                if (duringGeneration) throw new InvalidOperationException("Recovery write failed.", exception);
                throw;
            }
        }

        if (duringGeneration) store.AfterCodesAsync = AbortStatementAsync;
        else store.BeforeCountAsync = AbortStatementAsync;
        var code = CurrentCode(services, key);
        if (browser)
        {
            var page = CreateEnrollmentPage(controller, code);
            (await page.OnPostVerifyAsync()).Should().BeOfType<PageResult>();
            page.SetupCompleted.Should().BeFalse();
            page.HasRecoveryCodes.Should().BeFalse();
            page.ModelState.IsValid.Should().BeFalse();
            page.ModelState[string.Empty]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Contain("try again later");
            controller.User.Identity!.IsAuthenticated.Should().BeTrue();
        }
        else
        {
            var result = await controller.TwoFactorAuth(new TwoFactorRequest { Enable = true, TwoFactorCode = code });
            AssertUnavailable(result);
        }

        aborted.Should().BeTrue();
        log.EventReason.Should().Be("authenticator_verification_unavailable");
        (await database.SaveChangesAsync()).Should().Be(0);
        using var verify = services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = (await persisted.FindByIdAsync(user.Id))!;
        account.TwoFactorEnabled.Should().BeFalse();
        account.SecurityStamp.Should().Be(stamp);
        (await persisted.GetAuthenticationTokenAsync(account, AuthenticatorReplay.Provider, AuthenticatorReplay.Name)).Should().BeNull();
        (await persisted.CountRecoveryCodesAsync(account)).Should().Be(previous == null ? 0 : 1);
        if (previous != null)
            (await persisted.RedeemTwoFactorRecoveryCodeAsync(account, previous)).Succeeded.Should().BeTrue();
    }

    [Theory]
    [DataInline]
    public async Task Recovery_Code_Count_Failure_Should_Persist_Api_Enrollment_And_Keep_The_Previous_Code(DrnTestContext context)
    {
        var services = await CreateServicesAsync(context);
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, key) = await CreateSetupUserAsync(users);
        var previousCode = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        var controller = await CreateControllerAsync(scope.ServiceProvider, user);
        var store = (InterruptibleStore)scope.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>();
        store.BeforeCountAsync = () => throw new InvalidOperationException("Recovery code count unavailable.");

        var result = await controller.TwoFactorAuth(new TwoFactorRequest
        {
            Enable = true, TwoFactorCode = CurrentCode(services, key)
        });

        var response = result.Should().BeOfType<Ok<TwoFactorResponse>>().Which.Value!;
        response.IsTwoFactorEnabled.Should().BeTrue();
        response.RecoveryCodes.Should().BeNull();
        response.RecoveryCodesLeft.Should().Be(0);
        using var verify = services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = (await persisted.FindByIdAsync(user.Id))!;
        account.TwoFactorEnabled.Should().BeTrue();
        (await persisted.CountRecoveryCodesAsync(account)).Should().Be(1);
        (await persisted.RedeemTwoFactorRecoveryCodeAsync(account, previousCode)).Succeeded.Should().BeTrue();
    }
}
