using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

internal static class IdentityUnitTestSupport
{
    internal static async Task RunMailWorkerAsync(IServiceProvider services)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        await IdentityMailWorker.GetWorker(services).StartAsync(deadline.Token);
        await IdentityMailWorker.StopAndDrainAsync(services, deadline.Token);
    }

    internal static IIdentityAttemptStore<IdentityUser> ConfigureFactorAttempts(UserManager<IdentityUser> users)
    {
        var store = (IIdentityAttemptStore<IdentityUser>)users.ServiceProvider.GetRequiredService<IUserStore<IdentityUser>>();
        var active = false;
        store.IsAttemptActive.Returns(_ => active);
        store.ExecuteAttemptAsync(Arg.Any<IdentityUser>(), Arg.Any<Func<Task<FactorChangeResult>>>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                active = true;
                try { return await call.Arg<Func<Task<FactorChangeResult>>>()(); }
                finally { active = false; }
            });
        store.ExecuteAttemptAsync(Arg.Any<IdentityUser>(), Arg.Any<Func<Task<AuthenticatorProvision>>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<Func<Task<AuthenticatorProvision>>>()());
        users.SupportsUserLockout.Returns(true);
        users.GetLockoutEnabledAsync(Arg.Any<IdentityUser>()).Returns(true);
        users.AccessFailedAsync(Arg.Any<IdentityUser>()).Returns(IdentityResult.Success);
        users.ResetAccessFailedCountAsync(Arg.Any<IdentityUser>()).Returns(IdentityResult.Success);
        return store;
    }

    internal static UserManager<IdentityUser> CreateUserManager(IdentityOptions? options = null) =>
        IdentityManagerSubstitutes.CreateUserManager(Substitute.For<IIdentityAttemptStore<IdentityUser>>(), options);

    internal static SignInManager<IdentityUser> CreateSignInManager(UserManager<IdentityUser> users)
    {
        users.Options.Tokens.ProviderMap[users.Options.Tokens.AuthenticatorTokenProvider] =
            new TokenProviderDescriptor(typeof(DrnAuthenticatorTokenProvider<IdentityUser>));
        return IdentityManagerSubstitutes.CreateSignInManager(users);
    }

    internal static TestDrnSignInManager CreateTestDrnSignInManager(
        UserManager<IdentityUser> users,
        HttpContext httpContext,
        ILogger<DrnSignInManager<IdentityUser>> logger,
        IdentityOptions? identityOptions = null,
        AuthenticationClaimConfig? claims = null)
    {
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(httpContext);
        return new TestDrnSignInManager(
            users,
            accessor,
            Substitute.For<IUserClaimsPrincipalFactory<IdentityUser>>(),
            Options.Create(identityOptions ?? new IdentityOptions()),
            logger,
            Substitute.For<IAuthenticationSchemeProvider>(),
            Substitute.For<IUserConfirmation<IdentityUser>>(),
            claims ?? AuthenticationClaimConfig.Default)
        {
            Context = httpContext
        };
    }

    internal static int CountLoggedEvents(ILogger logger, EventId eventId) =>
        logger.ReceivedCalls().Count(call =>
            call.GetMethodInfo().Name == nameof(ILogger.Log) &&
            Equals(call.GetArguments()[1], eventId));

    internal sealed class TestDrnSignInManager(
        UserManager<IdentityUser> users,
        IHttpContextAccessor accessor,
        IUserClaimsPrincipalFactory<IdentityUser> factory,
        IOptions<IdentityOptions> options,
        ILogger<DrnSignInManager<IdentityUser>> logger,
        IAuthenticationSchemeProvider schemes,
        IUserConfirmation<IdentityUser> confirmation,
        AuthenticationClaimConfig claims)
        : DrnSignInManager<IdentityUser>(users, accessor, factory, options, logger, schemes, confirmation, claims)
    {
        internal bool SimulateSingleFactorSuccess { get; set; }
        internal bool SimulateTwoFactorLockedOut { get; set; }

        public override Task<SignInResult> PasswordSignInAsync(IdentityUser user, string password, bool isPersistent, bool lockoutOnFailure) =>
            SimulateSingleFactorSuccess
                ? Task.FromResult(SignInResult.Success)
                : base.PasswordSignInAsync(user, password, isPersistent, lockoutOnFailure);

        public override Task<SignInResult> TwoFactorAuthenticatorSignInAsync(string code, bool isPersistent, bool rememberClient) =>
            SimulateTwoFactorLockedOut
                ? Task.FromResult(SignInResult.LockedOut)
                : base.TwoFactorAuthenticatorSignInAsync(code, isPersistent, rememberClient);
    }
}
