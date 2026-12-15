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
    [DataInlineUnit(false, false)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(true, true)]
    public async Task Rejected_Ticket_Should_Clear_Local_Cookie_And_SessionStore_Without_Following_ForwardSignOut(
        bool staleStamp, bool scopedEvents)
    {
        const string sessionKey = "unconfirmed-session";
        const string newSessionKey = "replacement-session";
        const string forwardedScheme = "External";
        var scheme = IdentityConstants.ApplicationScheme;
        var user = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>, IUserSecurityStampStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(staleStamp);
        ((IUserSecurityStampStore<IdentityUser>)store).GetSecurityStampAsync(user, Arg.Any<CancellationToken>()).Returns("current");

        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, user.Id),
            new Claim(new IdentityOptions().ClaimsIdentity.SecurityStampClaimType, "old")
        ], scheme));
        var issued = DateTimeOffset.UtcNow.AddMinutes(-9);
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties { IssuedUtc = issued, ExpiresUtc = issued.AddMinutes(10) }, scheme);
        var ticketStore = Substitute.For<ITicketStore>();
        ticketStore.StoreAsync(Arg.Any<AuthenticationTicket>(), Arg.Any<HttpContext>(), Arg.Any<CancellationToken>()).Returns(sessionKey, newSessionKey);
        ticketStore.RetrieveAsync(sessionKey, Arg.Any<HttpContext>(), Arg.Any<CancellationToken>()).Returns(ticket);

        var externalSignOuts = new SignOutTracker();
        var services = new ServiceCollection().AddLogging()
            .AddSingleton<IUserStore<IdentityUser>>(store)
            .AddSingleton(externalSignOuts)
            .AddTransient<TrackingSignOutHandler>();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.Configure<AuthenticationOptions>(options => options.AddScheme<TrackingSignOutHandler>(forwardedScheme, displayName: null));
        if (staleStamp)
            services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero);
        services.AddScoped<CookieAuthenticationEvents>();
        services.ConfigureApplicationCookie(options =>
        {
            if (scopedEvents) options.EventsType = typeof(CookieAuthenticationEvents);
            options.SessionStore = ticketStore;
            options.SlidingExpiration = true;
            options.ForwardSignOut = forwardedScheme;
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

        scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>().Context = http;
        (await http.AuthenticateAsync(scheme)).Succeeded.Should().BeFalse();
        if (staleStamp)
        {
            // Identity also clears the temporary and remembered two-factor cookies on stamp failure.
            var deletion = http.Response.Headers.SetCookie.Select(value => SetCookieHeaderValue.Parse(value!))
                .Should().ContainSingle(header => header.Name.Value == sessionCookie.Name.Value).Which;
            (deletion.Expires < DateTimeOffset.UtcNow || deletion.MaxAge < TimeSpan.Zero).Should().BeTrue();
        }
        else AssertApplicationCookieDeleted(http);
        AssertCookieCachePolicy(http);
        await ticketStore.Received(1).RemoveAsync(sessionKey, http, Arg.Any<CancellationToken>());
        externalSignOuts.Count.Should().Be(0);

        await http.SignInAsync(scheme, principal);
        await response.StartAsync();
        await ticketStore.Received(1).StoreAsync(Arg.Any<AuthenticationTicket>(), http, Arg.Any<CancellationToken>());
        await ticketStore.DidNotReceiveWithAnyArgs().RenewAsync(default!, default!, default!, default);
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        var replacement = SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.Last()!);
        var replacementTicket = options.TicketDataFormat.Unprotect(Uri.UnescapeDataString(replacement.Value.Value!));
        replacementTicket!.Principal.Claims.Should().ContainSingle().Which.Value.Should().Be(newSessionKey);

        using var explicitSignOutScope = provider.CreateScope();
        var explicitSignOutHttp = new DefaultHttpContext { RequestServices = explicitSignOutScope.ServiceProvider };
        await explicitSignOutHttp.SignOutAsync(scheme);
        externalSignOuts.Count.Should().Be(1);
    }

    [Theory]
    [DataInlineUnit(false, false, false)]
    [DataInlineUnit(false, true, false)]
    [DataInlineUnit(true, false, false)]
    [DataInlineUnit(true, true, false)]
    [DataInlineUnit(true, false, true)]
    [DataInlineUnit(true, true, true)]
    public async Task Forced_Browser_SignOut_Should_Remove_The_Local_Session_And_Auxiliary_Cookies(
        bool forward, bool serverSession, bool drn)
    {
        const string forwarded = "HostLogout";
        var scheme = IdentityConstants.ApplicationScheme;
        var tracker = new SignOutTracker();
        var localSignOuts = 0;
        var store = Substitute.For<ITicketStore>();
        AuthenticationTicket? stored = null;
        store.StoreAsync(Arg.Any<AuthenticationTicket>(), Arg.Any<HttpContext>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                stored = call.Arg<AuthenticationTicket>();
                return "session";
            });
        store.RetrieveAsync("session", Arg.Any<HttpContext>(), Arg.Any<CancellationToken>()).Returns(_ => stored);
        store.When(x => x.RemoveAsync("session", Arg.Any<HttpContext>(), Arg.Any<CancellationToken>())).Do(_ => stored = null);
        var services = new ServiceCollection().AddLogging().AddSingleton(tracker).AddTransient<TrackingSignOutHandler>()
            .AddSingleton(Substitute.For<IUserStore<IdentityUser>>());
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        if (drn) services.AddDrnIdentityApiEndpoints<IdentityUser>();
        else services.AddIdentityApiEndpoints<IdentityUser>();
        services.AddDrnIdentityMfaPolicies();
        services.Configure<AuthenticationOptions>(options => options.AddScheme<TrackingSignOutHandler>(forwarded, null));
        services.ConfigureApplicationCookie(options =>
        {
            options.Events.OnSigningOut = _ => { localSignOuts++; return Task.CompletedTask; };
            if (serverSession) options.SessionStore = store;
            if (forward) options.ForwardSignOut = forwarded;
        });
        await using var provider = services.BuildServiceProvider();
        using var issue = provider.CreateScope();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user")], scheme));
        var initial = new DefaultHttpContext { RequestServices = issue.ServiceProvider };
        await initial.SignInAsync(scheme, principal);
        var cookie = SetCookieHeaderValue.Parse(initial.Response.Headers.SetCookie.Single()!);
        using var request = provider.CreateScope();
        var http = new DefaultHttpContext { RequestServices = request.ServiceProvider, User = principal };
        http.Request.Headers.Cookie = $"{cookie.Name}={cookie.Value}";
        var manager = request.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>();
        manager.Context = http;
        (await http.AuthenticateAsync(scheme)).Succeeded.Should().BeTrue();

        await manager.SignOutForRevocationAsync(principal, "expired_two_factor_sign_out", httpContext: http);

        localSignOuts.Should().Be(1);
        tracker.Count.Should().Be(0);
        http.User.Identity!.IsAuthenticated.Should().BeFalse();
        var cookies = request.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>();
        foreach (var name in new[] { scheme, IdentityConstants.ExternalScheme, IdentityConstants.TwoFactorUserIdScheme })
        {
            var deletion = http.Response.Headers.SetCookie.Select(header => SetCookieHeaderValue.Parse(header!))
                .Should().ContainSingle(header => header.Name.Value == cookies.Get(name).Cookie.Name).Which;
            (deletion.Expires < DateTimeOffset.UtcNow || deletion.MaxAge < TimeSpan.Zero).Should().BeTrue();
        }
        if (serverSession)
        {
            await store.Received(1).RemoveAsync("session", http, Arg.Any<CancellationToken>());
            using var retry = provider.CreateScope();
            var next = new DefaultHttpContext { RequestServices = retry.ServiceProvider };
            next.Request.Headers.Cookie = http.Request.Headers.Cookie;
            (await next.AuthenticateAsync(scheme)).Succeeded.Should().BeFalse();
        }
    }

    [Fact]
    public async Task Validator_Triggered_Cookie_Write_Should_Prevent_Overwriting_On_Rejection()
    {
        var user = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        var accessor = new HttpContextAccessor();
        var validator = Substitute.For<IConfirmedEmailTicketValidator<IdentityUser>>();
        validator.IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>()).Returns(async _ =>
        {
            var replacement = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, user.Id), new Claim("replaced-by-validator", "true")],
                IdentityConstants.ApplicationScheme));
            await accessor.HttpContext!.SignInAsync(IdentityConstants.ApplicationScheme, replacement);
            return false;
        });

        var signOuts = 0;
        var services = new ServiceCollection().AddLogging()
            .AddSingleton<IUserStore<IdentityUser>>(store)
            .AddSingleton(validator);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.ConfigureApplicationCookie(options =>
        {
            options.SlidingExpiration = true;
            options.Events.OnSigningOut = _ => { signOuts++; return Task.CompletedTask; };
        });
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var (http, response) = CreateStartableCookieRequest(scope.ServiceProvider, user.Id, TimeSpan.FromMinutes(9));
        accessor.HttpContext = http;

        (await http.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Succeeded.Should().BeFalse();
        await response.StartAsync();

        signOuts.Should().Be(0);
        var setCookie = SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.ToArray().Should().ContainSingle().Which);
        setCookie.Value.Value.Should().NotBeNullOrEmpty();
    }

    [Theory]
    [DataInlineUnit("remove-actor", false)]
    [DataInlineUnit("replace-without-actor", false)]
    [DataInlineUnit("replace-equivalent", true)]
    [DataInlineUnit("change-bootstrap", false)]
    [DataInlineUnit("change-actor-bootstrap", false)]
    public async Task Issued_Actor_Chain_Should_Be_Preserved_And_Compared_Across_Host_Principal_Changes(string change, bool accepted)
    {
        var user = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        List<bool> validations = [];
        var validator = Substitute.For<IConfirmedEmailTicketValidator<IdentityUser>>();
        validator.IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>()).Returns(call =>
        {
            var identity = (ClaimsIdentity)call.Arg<ClaimsPrincipal>().Identity!;
            var valid = identity.BootstrapContext is "issued" &&
                        identity.Actor?.FindFirst("act")?.Value == "delegator" &&
                        identity.Actor?.Actor?.FindFirst("act")?.Value == "outer-delegator" &&
                        identity.Actor?.Actor?.BootstrapContext is "outer";
            validations.Add(valid);
            return valid;
        });

        var services = new ServiceCollection().AddLogging()
            .AddSingleton<IUserStore<IdentityUser>>(store)
            .AddSingleton(validator);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.ConfigureApplicationCookie(options =>
        {
            options.SlidingExpiration = false;
            options.Events.OnValidatePrincipal = context =>
            {
                var current = (ClaimsIdentity)context.Principal!.Identity!;
                switch (change)
                {
                    case "remove-actor":
                        current.Actor = null;
                        break;
                    case "replace-without-actor":
                        context.ReplacePrincipal(new ClaimsPrincipal(new ClaimsIdentity(current.Claims, context.Scheme.Name)
                            { BootstrapContext = current.BootstrapContext }));
                        break;
                    case "replace-equivalent":
                        context.ReplacePrincipal(new ClaimsPrincipal(current.Clone()));
                        break;
                    case "change-bootstrap":
                        current.BootstrapContext = "changed";
                        break;
                    case "change-actor-bootstrap":
                        current.Actor!.Actor!.BootstrapContext = "changed";
                        break;
                }
                return Task.CompletedTask;
            };
        });
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var outerActor = new ClaimsIdentity([new Claim("act", "outer-delegator")], "OuterActor") { BootstrapContext = "outer" };
        var actor = new ClaimsIdentity([new Claim("act", "delegator")], "Actor") { Actor = outerActor };
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id)], IdentityConstants.ApplicationScheme)
            { Actor = actor, BootstrapContext = "issued" };
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity),
            new AuthenticationProperties { IssuedUtc = DateTimeOffset.UtcNow.AddMinutes(-1), ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(9) },
            IdentityConstants.ApplicationScheme);
        var (http, response) = CreateStartableHttpContext(scope.ServiceProvider);
        http.Request.Headers.Cookie = $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";

        var result = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        await response.StartAsync();

        result.Succeeded.Should().Be(accepted);
        validations.Should().Equal(true, accepted);
    }

    private static void AssertApplicationCookieDeleted(HttpContext http)
    {
        var options = http.RequestServices.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var deleted = SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.ToArray().Should().ContainSingle().Which);
        deleted.Name.Value.Should().Be(options.Cookie.Name);
        (deleted.Expires < DateTimeOffset.UtcNow || deleted.MaxAge < TimeSpan.Zero).Should().BeTrue();
    }

    private static void AssertCookieCachePolicy(HttpContext http)
    {
        http.Response.Headers.CacheControl.ToString().Should().Be("no-cache,no-store");
        http.Response.Headers.Pragma.ToString().Should().Be("no-cache");
        http.Response.Headers.Expires.ToString().Should().Be("Thu, 01 Jan 1970 00:00:00 GMT");
    }

    [Theory]
    [DataInlineUnit(false, false)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, true)]
    public async Task Replacing_The_Account_Should_Require_Confirmation_Of_The_Issued_Account(bool registerValidator, bool deleted)
    {
        var issued = new IdentityUser();
        var replacement = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(issued.Id, Arg.Any<CancellationToken>()).Returns(deleted ? null : issued);
        store.FindByIdAsync(replacement.Id, Arg.Any<CancellationToken>()).Returns(replacement);
        store.GetEmailConfirmedAsync(replacement, Arg.Any<CancellationToken>()).Returns(true);
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store);
        if (registerValidator)
        {
            var validator = Substitute.For<IConfirmedEmailTicketValidator<IdentityUser>>();
            validator.IsCurrentAsync(Arg.Any<IdentityUser>(), Arg.Any<ClaimsPrincipal>()).Returns(true);
            services.AddSingleton(validator);
        }
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.ConfigureApplicationCookie(options => options.Events.OnValidatePrincipal = context =>
        {
            context.ReplacePrincipal(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, replacement.Id)], context.Scheme.Name)));
            return Task.CompletedTask;
        });
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var http = CreateCookieRequest(scope.ServiceProvider, issued.Id, TimeSpan.FromMinutes(1));

        (await http.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Succeeded.Should().BeFalse();
        await store.Received(deleted ? 0 : 1).GetEmailConfirmedAsync(issued, Arg.Any<CancellationToken>());
    }
}
