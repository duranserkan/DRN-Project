using System.Security.Claims;
using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Controllers.User;
using Sample.Hosted.Pages.User.Management;
using Sample.Infra.Databases.SampleIdentity;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class FactorManagementTests
{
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
        static void InterruptSave(object? sender, Microsoft.EntityFrameworkCore.SavingChangesEventArgs args) => FailWrite();
        if (interruption == "after-key")
            store.AfterKey = FailWrite;
        else if (interruption == "cancel-after-codes")
            store.AfterCodes = cancellation.Cancel;
        else
            database.SavingChanges += InterruptSave;

        Func<Task> remove = () => controller.TwoFactorAuth(new TwoFactorRequest { Enable = false });
        if (interruption == "cancel-after-codes")
            await remove.Should().ThrowAsync<OperationCanceledException>();
        else
            await remove.Should().ThrowAsync<InvalidOperationException>().WithMessage("Interrupted factor write.");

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
    [DataInline(false, false, false)]
    [DataInline(true, false, false)]
    [DataInline(false, true, false)]
    [DataInline(true, true, false)]
    [DataInline(true, true, true)]
    public async Task Recovery_Code_Failure_Should_Keep_Enrollment_And_Previous_Codes(
        DrnTestContext context, bool regenerate, bool browser, bool cancel)
    {
        var services = await CreateServicesAsync(context);
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var credentials = CredentialsProvider.GenerateCredentials();
        var user = await PageTestHelper.CreateConfirmedUserAsync(users, credentials.EmailAddress, credentials.Password);
        (await users.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
        var key = (await users.GetAuthenticatorKeyAsync(user))!;
        string? previousCode = null;
        if (regenerate)
        {
            (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();
            previousCode = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        }
        var stamp = user.SecurityStamp;
        var controller = await CreateControllerAsync(scope.ServiceProvider, user);
        var store = (InterruptibleStore)scope.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>();
        var codesStaged = false;
        store.AfterCodes = () =>
        {
            codesStaged = true;
            if (cancel) throw new OperationCanceledException();
            FailWrite();
        };
        if (browser)
        {
            var page = ActivatorUtilities.CreateInstance<EnableAuthenticator>(scope.ServiceProvider);
            page.PageContext = new PageContext { HttpContext = controller.HttpContext };
            page.QrCodeVerify = new QrCodeVerifyModel { Code = TotpUtils.GenerateTotpCode(key) };
            if (cancel)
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
                ? new TwoFactorRequest { ResetRecoveryCodes = true }
                : new TwoFactorRequest { Enable = true, TwoFactorCode = TotpUtils.GenerateTotpCode(key) };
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
        codesStaged.Should().BeTrue();
        (await scope.ServiceProvider.GetRequiredService<SampleIdentityContext>().SaveChangesAsync()).Should().Be(0);
        using var verify = services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = (await persisted.FindByIdAsync(user.Id))!;
        account.TwoFactorEnabled.Should().BeTrue();
        (account.SecurityStamp != stamp).Should().Be(!regenerate);
        (await persisted.GetAuthenticatorKeyAsync(account)).Should().Be(key);
        (await persisted.CountRecoveryCodesAsync(account)).Should().Be(regenerate ? 1 : 0);
        if (previousCode != null)
            (await persisted.RedeemTwoFactorRecoveryCodeAsync(account, previousCode)).Succeeded.Should().BeTrue();
    }

    [Theory]
    [DataInline]
    public async Task Recovery_Code_Count_Failure_Should_Persist_Api_Enrollment_And_Keep_The_Previous_Code(DrnTestContext context)
    {
        var services = await CreateServicesAsync(context);
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var credentials = CredentialsProvider.GenerateCredentials();
        var user = await PageTestHelper.CreateConfirmedUserAsync(users, credentials.EmailAddress, credentials.Password);
        (await users.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
        var key = (await users.GetAuthenticatorKeyAsync(user))!;
        var previousCode = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        var controller = await CreateControllerAsync(scope.ServiceProvider, user);
        var store = (InterruptibleStore)scope.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>();
        store.BeforeCount = () => throw new InvalidOperationException("Recovery code count unavailable.");

        var result = await controller.TwoFactorAuth(new TwoFactorRequest
        {
            Enable = true, TwoFactorCode = TotpUtils.GenerateTotpCode(key)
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

    [Theory]
    [DataInline]
    public async Task Concurrent_Disable_And_Reset_Should_Persist_Only_The_Winning_Key(DrnTestContext context)
    {
        using var client = await context.ApplicationContext.CreateClientAsync<SampleProgram>();
        var services = context.ApplicationContext.GetCreatedApplication<SampleProgram>()!.Services;
        using var first = services.CreateScope();
        using var second = services.CreateScope();
        var users = first.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, _, key) = await PageTestHelper.CreateMfaUserAsync(users);
        var code = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 1))!.Single();
        var stamp = user.SecurityStamp;
        // Both requests start from the same concurrency stamp in independent EF contexts.
        var other = (await second.ServiceProvider.GetRequiredService<UserManager<SampleUser>>().FindByIdAsync(user.Id))!;
        var disable = await CreateControllerAsync(first.ServiceProvider, user);
        var reset = await CreateControllerAsync(second.ServiceProvider, other);

        var results = await Task.WhenAll(disable.TwoFactorAuth(new TwoFactorRequest { Enable = false }),
            reset.TwoFactorAuth(new TwoFactorRequest { ResetSharedKey = true }));

        var winner = results.OfType<Ok<TwoFactorResponse>>().Should().ContainSingle().Which.Value!;
        var failure = results.OfType<ValidationProblem>().Should().ContainSingle().Which;
        failure.ProblemDetails.Errors.Should().ContainKey(nameof(IdentityErrorDescriber.ConcurrencyFailure));
        winner.SharedKey.Should().NotBeNullOrEmpty().And.NotBe(key);
        using var verify = services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = (await persisted.FindByIdAsync(user.Id))!;
        account.TwoFactorEnabled.Should().BeFalse();
        account.SecurityStamp.Should().NotBe(stamp);
        (await persisted.GetAuthenticatorKeyAsync(account)).Should().Be(winner.SharedKey);
        (await persisted.CountRecoveryCodesAsync(account)).Should().Be(0);
        (await persisted.RedeemTwoFactorRecoveryCodeAsync(account, code)).Succeeded.Should().BeFalse();
    }

    private static async Task<IServiceProvider> CreateServicesAsync(DrnTestContext context)
    {
        var app = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
            services.Replace(ServiceDescriptor.Scoped<IUserStore<SampleUser>, InterruptibleStore>())));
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

    private static void FailWrite() => throw new InvalidOperationException("Interrupted factor write.");

    private sealed class InterruptibleStore(SampleIdentityContext context, IIdentityMfaSecretProtector protector)
        : DrnProtectedUserStore<SampleUser, IdentityRole, SampleIdentityContext, string>(context, protector)
    {
        internal Action? AfterKey { get; set; }
        internal Action? AfterCodes { get; set; }
        internal Action? BeforeCount { get; set; }

        public override Task<int> CountCodesAsync(SampleUser user, CancellationToken cancellationToken)
        {
            BeforeCount?.Invoke();
            return base.CountCodesAsync(user, cancellationToken);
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
        }
    }
}
