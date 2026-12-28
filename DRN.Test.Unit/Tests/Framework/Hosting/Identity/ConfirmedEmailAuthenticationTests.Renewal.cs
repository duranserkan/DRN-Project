using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Utils.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public partial class ConfirmedEmailAuthenticationTests
{
    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Account_Lookup_Failure_Should_Preserve_Cookie_Without_Premature_Renewal(bool renewalDue)
    {
        var user = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        var failure = new InvalidOperationException("Account store unavailable.");
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(Task.FromException<IdentityUser?>(failure));
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.ConfigureApplicationCookie(options =>
        {
            options.SlidingExpiration = true;
            options.Events.OnValidatePrincipal = _ => Task.CompletedTask;
        });
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var (http, response) = CreateStartableCookieRequest(scope.ServiceProvider, user.Id, TimeSpan.FromMinutes(renewalDue ? 9 : 1));

        var authenticate = () => http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        (await authenticate.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        await response.StartAsync();
        http.Response.Headers.SetCookie.Should().BeEmpty();
        http.Response.Headers.CacheControl.Should().BeEmpty();
        http.Response.Headers.Pragma.Should().BeEmpty();
        http.Response.Headers.Expires.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Explicit_Cookie_Writes_Should_Survive_A_Lookup_Failure_During_Renewal(bool signOut)
    {
        var user = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        var failure = new InvalidOperationException("Account store unavailable.");
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(Task.FromException<IdentityUser?>(failure));
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        var signOuts = 0;
        services.ConfigureApplicationCookie(options =>
        {
            options.Events.OnSigningOut = _ => { signOuts++; return Task.CompletedTask; };
            options.Events.OnValidatePrincipal = async cookie =>
            {
                if (signOut) await cookie.HttpContext.SignOutAsync(cookie.Scheme.Name);
                else await cookie.HttpContext.SignInAsync(cookie.Scheme.Name, cookie.Principal!);
                cookie.ShouldRenew = true;
            };
        });
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var http = CreateCookieRequest(scope.ServiceProvider, user.Id, TimeSpan.FromMinutes(9));

        var authenticate = () => http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        (await authenticate.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        signOuts.Should().Be(signOut ? 1 : 0);
        if (signOut) AssertApplicationCookieDeleted(http);
        else SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.ToArray().Should().ContainSingle().Which).Value.Value.Should().NotBeNullOrEmpty();
    }

    [Theory]
    [DataInlineUnit(false, false)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, true)]
    public async Task Host_Rejection_During_Sliding_Renewal_Should_Avoid_Premature_Renewal_And_Respect_Host_SignOut(
        bool hostSignsOut, bool mfaOnly)
    {
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(Substitute.For<IUserEmailStore<IdentityUser>>());
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        var validations = 0;
        var signOuts = 0;
        services.ConfigureApplicationCookie(options =>
        {
            options.SlidingExpiration = true;
            options.Events.OnSigningOut = _ =>
            {
                signOuts++;
                return Task.CompletedTask;
            };
            options.Events.OnValidatePrincipal = async cookie =>
            {
                validations++;
                cookie.RejectPrincipal();
                if (hostSignsOut) await cookie.HttpContext.SignOutAsync(cookie.Scheme.Name);
            };
        });
        if (mfaOnly) services.AddDrnIdentityMfaPolicies();
        else services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var (http, response) = CreateStartableCookieRequest(scope.ServiceProvider, "rejected", TimeSpan.FromMinutes(9));

        (await http.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Succeeded.Should().BeFalse();
        await response.StartAsync();

        validations.Should().Be(1);
        signOuts.Should().Be(hostSignsOut ? 1 : 0);
        if (hostSignsOut) AssertApplicationCookieDeleted(http);
        else http.Response.Headers.SetCookie.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(false, false)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(true, true)]
    public async Task Sliding_Renewal_Should_Skip_Ticket_Removal_Without_SignOut_And_Propagate_Single_Removal_Failure(
        bool hostSignsOut, bool signOutAfterValidation)
    {
        const string sessionKey = "rejected-session";
        var scheme = IdentityConstants.ApplicationScheme;
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "rejected")], scheme));
        var issued = DateTimeOffset.UtcNow.AddMinutes(-9);
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties { IssuedUtc = issued, ExpiresUtc = issued.AddMinutes(10) }, scheme);
        var ticketStore = Substitute.For<ITicketStore>();
        ticketStore.StoreAsync(Arg.Any<AuthenticationTicket>(), Arg.Any<HttpContext>(), Arg.Any<CancellationToken>()).Returns(sessionKey);
        ticketStore.RetrieveAsync(sessionKey, Arg.Any<HttpContext>(), Arg.Any<CancellationToken>()).Returns(ticket);
        var failure = new IOException("Ticket removal failed.");
        ticketStore.RemoveAsync(sessionKey, Arg.Any<HttpContext>(), Arg.Any<CancellationToken>()).Returns(
            _ => Task.FromException(failure), _ => Task.FromException(new IOException("Ticket removal was retried.")));

        var user = new IdentityUser { Id = "rejected" };
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.ConfigureApplicationCookie(options =>
        {
            options.SessionStore = ticketStore;
            options.SlidingExpiration = true;
            options.Events.OnValidatePrincipal = async cookie =>
            {
                if (signOutAfterValidation)
                {
                    cookie.ReplacePrincipal(new ClaimsPrincipal(new ClaimsIdentity(principal.Identity!)));
                    return;
                }
                cookie.RejectPrincipal();
                if (hostSignsOut) await cookie.HttpContext.SignOutAsync(cookie.Scheme.Name);
            };
        });
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var signInScope = provider.CreateScope();
        var signIn = new DefaultHttpContext { RequestServices = signInScope.ServiceProvider };
        await signIn.SignInAsync(scheme, principal, ticket.Properties);
        var sessionCookie = SetCookieHeaderValue.Parse(signIn.Response.Headers.SetCookie.ToArray().Should().ContainSingle().Which);
        using var scope = provider.CreateScope();
        var (http, response) = CreateStartableHttpContext(scope.ServiceProvider);
        http.Request.Headers.Cookie = $"{sessionCookie.Name}={sessionCookie.Value}";

        if (!hostSignsOut)
        {
            (await http.AuthenticateAsync(scheme)).Succeeded.Should().BeFalse();
            await response.StartAsync();
            http.Response.Headers.SetCookie.Should().BeEmpty();
            await ticketStore.DidNotReceiveWithAnyArgs().RemoveAsync(default!, default!, default);
            return;
        }

        if (signOutAfterValidation)
            (await http.AuthenticateAsync(scheme)).Succeeded.Should().BeTrue();
        Func<Task> signOut = () => signOutAfterValidation ? http.SignOutAsync(scheme) : http.AuthenticateAsync(scheme);
        (await signOut.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);
        await response.StartAsync();
        http.Response.Headers.SetCookie.Should().BeEmpty();
        await ticketStore.Received(1).RemoveAsync(sessionKey, http, Arg.Any<CancellationToken>());
        await ticketStore.DidNotReceiveWithAnyArgs().RenewAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task Unconfirmed_Account_During_Sliding_Renewal_Should_Reject_And_Delete_Cookie_Once()
    {
        var user = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(false);
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        var signOuts = 0;
        services.ConfigureApplicationCookie(options =>
        {
            options.SlidingExpiration = true;
            options.Events.OnSigningOut = _ => { signOuts++; return Task.CompletedTask; };
        });
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var (http, response) = CreateStartableCookieRequest(scope.ServiceProvider, user.Id, TimeSpan.FromMinutes(9));

        (await http.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Succeeded.Should().BeFalse();
        await response.StartAsync();

        signOuts.Should().Be(1);
        AssertApplicationCookieDeleted(http);
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Sliding_Renewal_Should_Write_Only_When_Validation_Finishes_Before_Response_Starts(bool startDuringValidation)
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero));
        var user = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.PostConfigure<SecurityStampValidatorOptions>(options => options.TimeProvider = clock);
        services.ConfigureApplicationCookie(options =>
        {
            options.TimeProvider = clock;
            options.SlidingExpiration = true;
            options.Events.OnValidatePrincipal = async context =>
            {
                if (!startDuringValidation) return;
                context.ReplacePrincipal(new ClaimsPrincipal(((ClaimsIdentity)context.Principal!.Identity!).Clone()));
                await ((StartableHttpResponseFeature)context.HttpContext.Features.Get<IHttpResponseFeature>()!).StartAsync();
            };
        });
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var (http, response) = CreateStartableCookieRequest(scope.ServiceProvider, user.Id, TimeSpan.FromMinutes(9), persistent: true);

        (await http.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Succeeded.Should().BeTrue();
        http.Response.Headers.SetCookie.Should().BeEmpty();
        if (startDuringValidation)
        {
            response.HasStarted.Should().BeTrue();
            return;
        }

        await response.StartAsync();

        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var renewed = SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.ToArray().Should().ContainSingle().Which);
        renewed.Name.Value.Should().Be(options.Cookie.Name);
        renewed.Value.Value.Should().NotBeNullOrEmpty();
        var renewedTicket = options.TicketDataFormat.Unprotect(Uri.UnescapeDataString(renewed.Value.Value!));
        renewedTicket.Should().NotBeNull();
        renewedTicket!.Principal.FindFirstValue(ClaimTypes.NameIdentifier).Should().Be(user.Id);
        renewedTicket.Properties.IssuedUtc.Should().Be(clock.UtcNow);
        renewedTicket.Properties.ExpiresUtc.Should().Be(clock.UtcNow.AddMinutes(10));
        renewed.Expires.Should().Be(clock.UtcNow.AddMinutes(10));
        AssertCookieCachePolicy(http);
    }

    [Theory]
    [DataInlineUnit(false, false)]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(true, true)]
    public async Task Sliding_Renewal_Should_Renew_From_Original_Principal_While_Explicit_Renewal_Persists_Replacement(
        bool explicitHostRenewal, bool mutateInPlace)
    {
        const string requestOnlyClaim = "request-only";
        var user = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.ConfigureApplicationCookie(options =>
        {
            options.SlidingExpiration = true;
            options.Events.OnValidatePrincipal = context =>
            {
                if (mutateInPlace)
                {
                    ((ClaimsIdentity)context.Principal!.Identity!).AddClaim(new Claim(requestOnlyClaim, "true"));
                }
                else
                {
                    var replacement = new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, user.Id), new Claim(requestOnlyClaim, "true")],
                        context.Scheme.Name);
                    context.ReplacePrincipal(new ClaimsPrincipal(replacement));
                }

                context.Properties.IsPersistent = true;
                context.Properties.IssuedUtc = DateTimeOffset.UnixEpoch;
                context.Properties.ExpiresUtc = DateTimeOffset.UnixEpoch.AddHours(1);
                context.ShouldRenew = explicitHostRenewal;

                return Task.CompletedTask;
            };
        });
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var (http, response) = CreateStartableCookieRequest(scope.ServiceProvider, user.Id, TimeSpan.FromMinutes(9));

        var result = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        await response.StartAsync();

        result.Succeeded.Should().BeTrue();
        result.Principal!.HasClaim(requestOnlyClaim, "true").Should().BeTrue();

        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var renewed = SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.ToArray().Should().ContainSingle().Which);
        renewed.Name.Value.Should().Be(options.Cookie.Name);
        var renewedTicket = options.TicketDataFormat.Unprotect(Uri.UnescapeDataString(renewed.Value.Value!));
        renewedTicket.Should().NotBeNull();
        renewedTicket!.Principal.FindFirstValue(ClaimTypes.NameIdentifier).Should().Be(user.Id);
        renewedTicket.Principal.HasClaim(requestOnlyClaim, "true").Should().Be(explicitHostRenewal);
        renewedTicket.Properties.IsPersistent.Should().Be(explicitHostRenewal);
        (renewedTicket.Properties.ExpiresUtc - renewedTicket.Properties.IssuedUtc).Should()
            .Be(explicitHostRenewal ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(10));
        renewed.Expires.HasValue.Should().Be(explicitHostRenewal);
        AssertCookieCachePolicy(http);
    }
}
