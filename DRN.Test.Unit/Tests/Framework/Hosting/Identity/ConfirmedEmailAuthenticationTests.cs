using DRN.Framework.Hosting.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public class ConfirmedEmailAuthenticationTests
{
    [Fact]
    public void PostConfigure_Should_Not_Disable_Required_Email_Confirmation()
    {
        var services = new ServiceCollection();
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        services.PostConfigure<IdentityOptions>(options => options.SignIn.RequireConfirmedEmail = false);
        using var provider = services.BuildServiceProvider();

        Action resolve = () => _ = provider.GetRequiredService<IOptions<IdentityOptions>>().Value;
        resolve.Should().Throw<OptionsValidationException>().WithMessage("*A confirmed email is required*");
    }

    [Fact]
    public async Task Registration_Should_Keep_The_Host_Authentication_Service()
    {
        const string scheme = "External";
        var hostAuthentication = Substitute.For<IAuthenticationService>();
        var services = new ServiceCollection().AddSingleton(hostAuthentication);
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        var expected = AuthenticateResult.NoResult();
        hostAuthentication.AuthenticateAsync(http, scheme).Returns(expected);

        (await http.AuthenticateAsync(scheme)).Should().BeSameAs(expected);
        await hostAuthentication.Received(1).AuthenticateAsync(http, scheme);
    }

    [Fact]
    public async Task Default_And_Explicit_Bearer_Authentication_Should_Check_Confirmation_Once_Per_Request()
    {
        var user = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);

        var results = await AuthenticateTwiceAsync(store, user.Id);

        results.Should().AllSatisfy(result => result.Succeeded.Should().BeTrue());
        await store.Received(1).GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>());
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Bearer_Authentication_Should_Reject_Missing_Or_Unconfirmed_Accounts(bool accountExists)
    {
        var user = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(accountExists ? user : null);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(false);

        var results = await AuthenticateTwiceAsync(store, user.Id);

        results.Should().AllSatisfy(result => result.Succeeded.Should().BeFalse());
        await store.Received(accountExists ? 1 : 0).GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>());
    }

    [Theory]
    [DataInlineUnit(true, true, true)]
    [DataInlineUnit(true, true, false)]
    [DataInlineUnit(true, false, true)]
    [DataInlineUnit(false, true, true)]
    [DataInlineUnit(false, true, false)]
    [DataInlineUnit(false, false, true)]
    public async Task Unchanged_Credentials_Should_Run_Each_Validator_Once_Until_Rejection(bool cookie, bool firstAccepts, bool secondAccepts)
    {
        var user = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        var first = Substitute.For<IConfirmedEmailTicketValidator<IdentityUser>>();
        var second = Substitute.For<IConfirmedEmailTicketValidator<IdentityUser>>();
        first.IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>()).Returns(firstAccepts);
        second.IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>()).Returns(secondAccepts);

        var results = await AuthenticateTwiceAsync(store, user.Id, cookie, first, second);

        results.Should().AllSatisfy(result => result.Succeeded.Should().Be(firstAccepts && secondAccepts));
        await first.Received(1).IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>());
        await second.Received(firstAccepts ? 1 : 0).IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>());
    }

    [Fact]
    public async Task Reinitializing_Handler_Should_Clear_Cached_Authentication_Result()
    {
        var user = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(false, true);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id)], IdentityConstants.BearerScheme));
        var stub = new StubSignInHandler(AuthenticateResult.Success(new AuthenticationTicket(principal, IdentityConstants.BearerScheme)));

        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store).AddSingleton(stub);
        services.AddIdentityCore<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var handler = new ConfirmedEmailHandler<IdentityUser, StubSignInHandler>(scope.ServiceProvider);
        var scheme = new AuthenticationScheme(IdentityConstants.BearerScheme, null, typeof(ConfirmedEmailHandler<IdentityUser, StubSignInHandler>));

        await handler.InitializeAsync(scheme, new DefaultHttpContext { RequestServices = scope.ServiceProvider });
        (await handler.AuthenticateAsync()).Succeeded.Should().BeFalse();

        await handler.InitializeAsync(scheme, new DefaultHttpContext { RequestServices = scope.ServiceProvider });
        (await handler.AuthenticateAsync()).Succeeded.Should().BeTrue();
        await store.Received(2).GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>());
    }

    private sealed class StubSignInHandler(AuthenticateResult result) : IAuthenticationSignInHandler
    {
        public Task InitializeAsync(AuthenticationScheme scheme, HttpContext context) => Task.CompletedTask;
        public Task<AuthenticateResult> AuthenticateAsync() => Task.FromResult(result);
        public Task ChallengeAsync(AuthenticationProperties? properties) => Task.CompletedTask;
        public Task ForbidAsync(AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignOutAsync(AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignInAsync(ClaimsPrincipal user, AuthenticationProperties? properties) => Task.CompletedTask;
    }

    private static async Task<AuthenticateResult[]> AuthenticateTwiceAsync(IUserEmailStore<IdentityUser> store, string userId,
        bool cookie = false, params IConfirmedEmailTicketValidator<IdentityUser>[] validators)
    {
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        foreach (var validator in validators) services.AddSingleton(validator);
        services.ConfigureApplicationCookie(options => options.Events.OnValidatePrincipal = _ => Task.CompletedTask);
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var scheme = cookie ? IdentityConstants.ApplicationScheme : IdentityConstants.BearerScheme;
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId)], scheme));
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) }, scheme);
        if (cookie)
        {
            var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
            http.Request.Headers.Cookie = $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";
        }
        else
        {
            var options = provider.GetRequiredService<IOptionsMonitor<BearerTokenOptions>>().Get(scheme);
            http.Request.Headers.Authorization = $"Bearer {options.BearerTokenProtector.Protect(ticket)}";
        }

        return [await http.AuthenticateAsync(), await http.AuthenticateAsync(scheme)];
    }
}
