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
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, true)]
    public async Task Sliding_Renewal_Should_Require_The_Original_Session_Start(bool legacy, bool validateEmail)
    {
        var clock = new TestTimeProvider(DateTimeOffset.UtcNow);
        var scheme = IdentityConstants.ApplicationScheme;
        var user = new IdentityUser { Id = "user" };
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.AddSingleton(Substitute.For<ISecurityStampValidator>());
        if (validateEmail) services.AddConfirmedEmailAuthentication<IdentityUser>();
        services.AddDrnIdentityMfaPolicies();
        services.ConfigureApplicationCookie(options =>
        {
            options.TimeProvider = clock;
            options.ExpireTimeSpan = TimeSpan.FromHours(24);
            options.SlidingExpiration = true;
        });
        await using var provider = services.BuildServiceProvider();
        using var issue = provider.CreateScope();
        var initial = new DefaultHttpContext { RequestServices = issue.ServiceProvider };
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id)], scheme));
        await initial.SignInAsync(scheme, principal);
        var cookie = SetCookieHeaderValue.Parse(initial.Response.Headers.SetCookie.Single()!);
        var header = $"{cookie.Name}={cookie.Value}";
        if (legacy)
        {
            var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
            var properties = new AuthenticationProperties { IssuedUtc = clock.UtcNow, ExpiresUtc = clock.UtcNow.AddHours(24) };
            header = $"{cookie.Name}={options.TicketDataFormat.Protect(new AuthenticationTicket(principal, properties, scheme))}";
        }

        clock.Advance(TimeSpan.FromHours(13));
        using var renewal = provider.CreateScope();
        var (http, response) = CreateStartableHttpContext(renewal.ServiceProvider);
        http.Request.Headers.Cookie = header;
        (await http.AuthenticateAsync(scheme)).Succeeded.Should().Be(!legacy);
        await response.StartAsync();
        if (legacy)
        {
            http.Response.Headers.SetCookie.Should().BeEmpty();
            return;
        }

        var renewed = SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.Single()!);
        clock.Advance(TimeSpan.FromHours(11));
        using var expired = provider.CreateScope();
        var (last, lastResponse) = CreateStartableHttpContext(expired.ServiceProvider);
        last.Request.Headers.Cookie = $"{renewed.Name}={renewed.Value}";
        (await last.AuthenticateAsync(scheme)).Succeeded.Should().BeFalse();
        await lastResponse.StartAsync();
        last.Response.Headers.SetCookie.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(false, false)]
    [DataInlineUnit(true, true)]
    [DataInlineUnit(false, true)]
    public async Task Stamp_Renewal_Should_Reject_Conflicting_Mfa_States_And_Propagate_Host_Failures(
        bool fullRegistration, bool hostFails)
    {
        var scheme = IdentityConstants.ApplicationScheme;
        var user = new IdentityUser("user");
        var store = Substitute.For<IUserEmailStore<IdentityUser>, IUserSecurityStampStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetUserIdAsync(user, Arg.Any<CancellationToken>()).Returns(user.Id);
        store.GetUserNameAsync(user, Arg.Any<CancellationToken>()).Returns(user.UserName);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        ((IUserSecurityStampStore<IdentityUser>)store).GetSecurityStampAsync(user, Arg.Any<CancellationToken>()).Returns("current");
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        if (fullRegistration) services.AddDrnIdentity<IdentityUser>();
        else services.AddDrnIdentityApiEndpoints<IdentityUser>();
        var failure = new System.Security.SecurityException("Host renewal failed.");
        var renewals = 0;
        services.Configure<SecurityStampValidatorOptions>(options =>
        {
            options.ValidationInterval = TimeSpan.Zero;
            options.OnRefreshingPrincipal = _ =>
            {
                renewals++;
                return hostFails ? Task.FromException(failure) : Task.CompletedTask;
            };
        });
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var (http, response) = CreateStartableHttpContext(scope.ServiceProvider);
        scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>().Context = http;
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        ClaimsIdentity Pending(string state) => new([
            new Claim(ClaimTypes.NameIdentifier, user.Id),
            new Claim(new IdentityOptions().ClaimsIdentity.SecurityStampClaimType, "current"),
            new Claim(ClaimTypes.AuthenticationMethod, state)
        ], scheme);
        var principal = new ClaimsPrincipal([Pending(MfaClaimValues.MfaSetupRequired), Pending(MfaClaimValues.MfaInProgress)]);
        var issued = DateTimeOffset.UtcNow.AddMinutes(-1);
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties
        {
            AllowRefresh = false, IssuedUtc = issued, ExpiresUtc = issued.AddMinutes(5)
        }, scheme);
        IdentityApplicationCookieEvents.RecordSessionStart(ticket.Properties, TimeProvider.System);
        http.Request.Headers.Cookie = $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";

        if (hostFails)
        {
            Func<Task> authenticate = () => http.AuthenticateAsync(scheme);
            (await authenticate.Should().ThrowAsync<System.Security.SecurityException>()).Which.Should().BeSameAs(failure);
            http.Response.Headers.SetCookie.Should().BeEmpty();
        }
        else
        {
            (await http.AuthenticateAsync(scheme)).Succeeded.Should().BeFalse();
            await response.StartAsync();
            AssertApplicationCookieDeleted(http);
        }
        renewals.Should().Be(1);
    }

    [Theory]
    [DataInlineUnit(MfaClaimValues.MfaSetupRequired, "renew")]
    [DataInlineUnit(MfaClaimValues.MfaInProgress, "renew")]
    [DataInlineUnit(MfaClaimValues.MfaSetupRequired, "stale")]
    [DataInlineUnit(MfaClaimValues.MfaSetupRequired, "other-account")]
    [DataInlineUnit(MfaClaimValues.MfaSetupRequired, "switch-state")]
    public async Task Stamp_Validation_Without_A_Renewal_Hook_Should_Preserve_Only_The_Issued_Restriction(string state, string scenario)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        var validator = Substitute.For<ISecurityStampValidator>();
        validator.ValidateAsync(Arg.Any<CookieValidatePrincipalContext>()).Returns(call =>
        {
            var context = call.Arg<CookieValidatePrincipalContext>();
            if (scenario == "stale")
                context.RejectPrincipal();
            else
            {
                var subject = new Claim(ClaimTypes.NameIdentifier, scenario == "other-account" ? "other" : "user");
                context.ReplacePrincipal(new ClaimsPrincipal(new ClaimsIdentity([subject], context.Scheme.Name)));
                context.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddHours(1);
                context.ShouldRenew = true;
            }
            return Task.CompletedTask;
        });
        services.AddSingleton(validator);
        services.AddDrnIdentityMfaPolicies();
        services.ConfigureApplicationCookie(options => options.Events.OnValidatePrincipal = context =>
        {
            if (scenario == "switch-state")
                context.ReplacePrincipal(new ClaimsPrincipal(new ClaimsIdentity([
                    new Claim(ClaimTypes.NameIdentifier, "user"),
                    new Claim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaInProgress)
                ], context.Scheme.Name)));
            return Task.CompletedTask;
        });
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var scheme = new AuthenticationScheme(IdentityConstants.ApplicationScheme, null, typeof(CookieAuthenticationHandler));
        var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme.Name);
        var identity = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "user"), new Claim(ClaimTypes.AuthenticationMethod, state)
        ], scheme.Name);
        var properties = new AuthenticationProperties { AllowRefresh = false, ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) };
        IdentityApplicationCookieEvents.RecordSessionStart(properties, TimeProvider.System);
        var deadline = properties.ExpiresUtc;
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), properties, scheme.Name);
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var validation = new CookieValidatePrincipalContext(http, scheme, options, ticket);

        await options.Events.ValidatePrincipal(validation);

        await validator.Received(1).ValidateAsync(validation);
        validation.ShouldRenew.Should().BeFalse();
        validation.Properties.ExpiresUtc.Should().Be(deadline);
        if (scenario == "renew") MfaPrincipal.HasState(validation.Principal, state).Should().BeTrue();
        else validation.Principal.Should().BeNull();
    }

    [Theory]
    [DataInlineUnit("before-mfa", false)]
    [DataInlineUnit("after-mfa", false)]
    [DataInlineUnit("mfa-only", false)]
    [DataInlineUnit("before-mfa", true)]
    [DataInlineUnit("after-mfa", true)]
    public async Task Scoped_Cookie_Events_Should_Respect_Fixed_Mfa_Expiry(string confirmedEmailRegistration, bool interleaveHostEvents)
    {
        var services = new ServiceCollection().AddLogging();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        if (confirmedEmailRegistration != "mfa-only")
        {
            var confirmedUser = new IdentityUser { Id = "user" };
            store.FindByIdAsync("user", Arg.Any<CancellationToken>()).Returns(confirmedUser);
            store.GetEmailConfirmedAsync(confirmedUser, Arg.Any<CancellationToken>()).Returns(true);
        }
        services.AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        var validator = Substitute.For<ISecurityStampValidator>();
        services.AddSingleton(validator);
        var hostValidations = 0;
        var dropRestriction = false;
        var sawIssuedCookie = false;
        services.AddScoped(_ => new CookieAuthenticationEvents
        {
            OnValidatePrincipal = async context =>
            {
                hostValidations++;
                await SecurityStampValidator.ValidatePrincipalAsync(context);
                sawIssuedCookie = context.HttpContext.Features.Get<IssuedCookie<IdentityUser>>() != null;
                if (dropRestriction)
                    context.ReplacePrincipal(new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, "user")], context.Scheme.Name)));
                context.ShouldRenew = true;
            }
        });
        static void UseScopedEvents(CookieAuthenticationOptions options) => options.EventsType = typeof(CookieAuthenticationEvents);
        if (!interleaveHostEvents) services.ConfigureApplicationCookie(UseScopedEvents);
        if (confirmedEmailRegistration == "before-mfa") services.AddConfirmedEmailAuthentication<IdentityUser>();
        if (interleaveHostEvents && confirmedEmailRegistration == "before-mfa")
            services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, UseScopedEvents);
        services.AddDrnIdentityMfaPolicies();
        if (interleaveHostEvents && confirmedEmailRegistration == "after-mfa")
            services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, UseScopedEvents);
        if (confirmedEmailRegistration == "after-mfa") services.AddConfirmedEmailAuthentication<IdentityUser>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var scheme = new AuthenticationScheme(IdentityConstants.ApplicationScheme, null, typeof(CookieAuthenticationHandler));
        var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme.Name);
        options.EventsType.Should().BeNull();
        foreach (var (restricted, replace) in new[] { (true, false), (false, false), (true, true) })
        {
            dropRestriction = replace;
            sawIssuedCookie = false;
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user")], scheme.Name);
            if (restricted) identity.AddClaim(new Claim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaInProgress));
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity),
                new AuthenticationProperties { AllowRefresh = false, IssuedUtc = DateTimeOffset.UtcNow }, scheme.Name);
            IdentityApplicationCookieEvents.RecordSessionStart(ticket.Properties, TimeProvider.System);
            var validation = new CookieValidatePrincipalContext(http, scheme, options, ticket);

            await options.Events.ValidatePrincipal(validation);

            await validator.Received(1).ValidateAsync(validation);
            (validation.Principal == null).Should().Be(replace);
            validation.ShouldRenew.Should().Be(!restricted);
            sawIssuedCookie.Should().Be(confirmedEmailRegistration != "mfa-only");
            http.Features.Get<IssuedCookie<IdentityUser>>().Should().BeNull();
        }
        hostValidations.Should().Be(3);
    }

    [Theory]
    [DataInlineUnit(false, false)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(true, true)]
    public async Task Cookie_Callback_Should_Validate_The_Stamp_Once_Per_Ticket(bool invokeOriginal, bool reject)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        var validator = Substitute.For<ISecurityStampValidator>();
        validator.ValidateAsync(Arg.Any<CookieValidatePrincipalContext>()).Returns(call =>
        {
            if (reject) call.Arg<CookieValidatePrincipalContext>().RejectPrincipal();
            return Task.CompletedTask;
        });
        services.AddScoped(_ => validator);
        services.AddDrnIdentityMfaPolicies();
        var callbacks = 0;
        services.ConfigureApplicationCookie(options =>
        {
            var original = options.Events.OnValidatePrincipal;
            options.Events.OnValidatePrincipal = async context =>
            {
                callbacks++;
                if (invokeOriginal) await original(context);
            };
        });
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var scheme = new AuthenticationScheme(IdentityConstants.ApplicationScheme, null, typeof(CookieAuthenticationHandler));
        var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme.Name);
        for (var i = 0; i < 2; i++)
        {
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(scheme.Name)), scheme.Name);
            IdentityApplicationCookieEvents.RecordSessionStart(ticket.Properties, TimeProvider.System);
            var validation = new CookieValidatePrincipalContext(http, scheme, options, ticket);

            await options.Events.ValidatePrincipal(validation);

            await validator.Received(1).ValidateAsync(validation);
            (validation.Principal == null).Should().Be(reject);
        }
        callbacks.Should().Be(reject ? 0 : 2);
    }
}
