using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

internal static class IdentityUnitTestSupport
{
    internal static IIdentityAttemptStore<SampleUser> ConfigureFactorAttempts(UserManager<SampleUser> users)
    {
        var store = (IIdentityAttemptStore<SampleUser>)users.ServiceProvider.GetRequiredService<IUserStore<SampleUser>>();
        var active = false;
        store.IsAttemptActive.Returns(_ => active);
        store.ExecuteAttemptAsync(Arg.Any<SampleUser>(), Arg.Any<Func<Task<FactorChangeResult>>>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                active = true;
                try { return await call.Arg<Func<Task<FactorChangeResult>>>()(); }
                finally { active = false; }
            });
        store.ExecuteAttemptAsync(Arg.Any<SampleUser>(), Arg.Any<Func<Task<AuthenticatorProvision>>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<Func<Task<AuthenticatorProvision>>>()());
        users.SupportsUserLockout.Returns(true);
        users.GetLockoutEnabledAsync(Arg.Any<SampleUser>()).Returns(true);
        users.AccessFailedAsync(Arg.Any<SampleUser>()).Returns(IdentityResult.Success);
        users.ResetAccessFailedCountAsync(Arg.Any<SampleUser>()).Returns(IdentityResult.Success);
        return store;
    }

    internal static UserManager<SampleUser> CreateUserManager(IdentityOptions? options = null,
        params IPasswordValidator<SampleUser>[] passwordValidators) =>
        CreateUserManagerWithStore(Substitute.For<IIdentityAttemptStore<SampleUser>>(), options, passwordValidators);

    internal static UserManager<SampleUser> CreateUserManagerWithStore(IUserStore<SampleUser> store, IdentityOptions? options = null,
        params IPasswordValidator<SampleUser>[] passwordValidators)
    {
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IUserStore<SampleUser>)).Returns(store);
        return Substitute.For<UserManager<SampleUser>>(store, Options.Create(options ?? new IdentityOptions()), new PasswordHasher<SampleUser>(),
            Array.Empty<IUserValidator<SampleUser>>(), passwordValidators, new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(),
            services, NullLogger<UserManager<SampleUser>>.Instance);
    }

    internal static SignInManager<SampleUser> CreateSignInManager(UserManager<SampleUser> users)
    {
        users.Options.Tokens.ProviderMap[users.Options.Tokens.AuthenticatorTokenProvider] =
            new TokenProviderDescriptor(typeof(DrnAuthenticatorTokenProvider<SampleUser>));
        return Substitute.For<SignInManager<SampleUser>>(
            users, Substitute.For<IHttpContextAccessor>(), Substitute.For<IUserClaimsPrincipalFactory<SampleUser>>(),
            Options.Create(new IdentityOptions()), NullLogger<SignInManager<SampleUser>>.Instance,
            Substitute.For<IAuthenticationSchemeProvider>(), Substitute.For<IUserConfirmation<SampleUser>>());
    }

    internal static TestDrnSignInManager CreateTestDrnSignInManager(
        UserManager<SampleUser> users,
        HttpContext httpContext,
        ILogger<DrnSignInManager<SampleUser>> logger,
        IdentityOptions? identityOptions = null,
        AuthenticationClaimConfig? claims = null)
    {
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(httpContext);
        return new TestDrnSignInManager(
            users,
            accessor,
            Substitute.For<IUserClaimsPrincipalFactory<SampleUser>>(),
            Options.Create(identityOptions ?? new IdentityOptions()),
            logger,
            Substitute.For<IAuthenticationSchemeProvider>(),
            Substitute.For<IUserConfirmation<SampleUser>>(),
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
        UserManager<SampleUser> users,
        IHttpContextAccessor accessor,
        IUserClaimsPrincipalFactory<SampleUser> factory,
        IOptions<IdentityOptions> options,
        ILogger<DrnSignInManager<SampleUser>> logger,
        IAuthenticationSchemeProvider schemes,
        IUserConfirmation<SampleUser> confirmation,
        AuthenticationClaimConfig claims)
        : DrnSignInManager<SampleUser>(users, accessor, factory, options, logger, schemes, confirmation, claims)
    {
        internal bool SimulateSingleFactorSuccess { get; set; }
        internal bool SimulateTwoFactorLockedOut { get; set; }

        public override Task<SignInResult> PasswordSignInAsync(SampleUser user, string password, bool isPersistent, bool lockoutOnFailure) =>
            SimulateSingleFactorSuccess
                ? Task.FromResult(SignInResult.Success)
                : base.PasswordSignInAsync(user, password, isPersistent, lockoutOnFailure);

        public override Task<SignInResult> TwoFactorAuthenticatorSignInAsync(string code, bool isPersistent, bool rememberClient) =>
            SimulateTwoFactorLockedOut
                ? Task.FromResult(SignInResult.LockedOut)
                : base.TwoFactorAuthenticatorSignInAsync(code, isPersistent, rememberClient);
    }
}
