using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using static DRN.Test.Unit.Tests.Framework.Hosting.Identity.IdentityUnitTestSupport;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

internal static class IdentityPageTestSupport
{
    internal static ForcedSignOutFixture CreateForcedSignOutFixture(DrnTestContextUnit services, bool mfaCompleted, string? mfaState)
    {
        var store = Substitute.For<IIdentityAttemptStore<IdentityUser>, IUserSecurityStampStore<IdentityUser>>();
        var users = IdentityManagerSubstitutes.CreateUserManager(store);
        ConfigureFactorAttempts(users);
        var user = new IdentityUser { Id = "user-1", Email = "user@example.com", UserName = "user@example.com" };
        var authService = Substitute.For<IAuthenticationService>();
        var logger = Substitute.For<ILogger<DrnSignInManager<IdentityUser>>>();
        logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        var options = new IdentityOptions();
        options.Tokens.ProviderMap[options.Tokens.AuthenticatorTokenProvider] =
            new TokenProviderDescriptor(typeof(DrnAuthenticatorTokenProvider<IdentityUser>));
        users.Options.Tokens.ProviderMap[users.Options.Tokens.AuthenticatorTokenProvider] =
            new TokenProviderDescriptor(typeof(DrnAuthenticatorTokenProvider<IdentityUser>));
        var principal = CreatePrincipal(authenticated: true, mfaCompleted: mfaCompleted, mfaState: mfaState);
        ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(options.ClaimsIdentity.SecurityStampClaimType, "issued"));
        services.ServiceCollection.AddSingleton(authService).AddSingleton<IUserStore<IdentityUser>>(store)
            .AddSingleton(AuthenticationClaimConfig.Default);
        var http = new DefaultHttpContext { RequestServices = services, User = principal };
        var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        http.Features.Set<IScopedLog>(log);
        var manager = CreateTestDrnSignInManager(users, http, logger, options);
        users.GetUserAsync(principal).Returns(user);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.GetUserId(Arg.Any<ClaimsPrincipal>()).Returns(user.Id);
        users.IsLockedOutAsync(user).Returns(false);
        return new ForcedSignOutFixture(users, manager, authService, logger, settings, log, http, user);
    }

    internal sealed class ForcedSignOutFixture(
        UserManager<IdentityUser> users,
        TestDrnSignInManager manager,
        IAuthenticationService authService,
        ILogger<DrnSignInManager<IdentityUser>> logger,
        AppSettings settings,
        ScopedLog log,
        DefaultHttpContext http,
        IdentityUser user) : IDisposable
    {
        internal UserManager<IdentityUser> Users { get; } = users;
        internal TestDrnSignInManager Manager { get; } = manager;
        internal IAuthenticationService AuthService { get; } = authService;
        internal ScopedLog Log { get; } = log;
        internal DefaultHttpContext Http { get; } = http;
        internal IdentityUser User { get; } = user;

        internal void AssertSingleRevocationAndSignedOut()
        {
            Http.User.Identity!.IsAuthenticated.Should().BeFalse();
            CountLoggedEvents(logger, HostingLogEvents.IdentityRevocation).Should().Be(1);
        }

        public void Dispose()
        {
            Users.Dispose();
            settings.Dispose();
        }
    }

    internal static IOptions<AuthorizationOptions> CreateAuthorizationOptions(bool mfaEnforced) => Options.Create(new AuthorizationOptions
    {
        DefaultPolicy = mfaEnforced
            ? new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
            : new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()
    });

    internal static ClaimsPrincipal CreatePrincipal(bool authenticated, bool mfaCompleted, string? mfaState)
    {
        if (!authenticated)
            return new ClaimsPrincipal(new ClaimsIdentity());

        List<Claim> claims = [new Claim(ClaimTypes.NameIdentifier, "user-1")];
        if (mfaCompleted)
            claims.Add(new Claim(AuthClaimTypes.AuthenticationMethods, MfaClaimValues.Amr));
        if (mfaState != null)
            claims.Add(new Claim(ClaimTypes.AuthenticationMethod, mfaState));

        return new ClaimsPrincipal(new ClaimsIdentity(claims, IdentityConstants.ApplicationScheme));
    }
}
