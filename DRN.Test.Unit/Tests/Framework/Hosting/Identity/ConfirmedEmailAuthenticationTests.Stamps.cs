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
    [DataInlineUnit(false, false, 13)]
    [DataInlineUnit(true, false, 13)]
    [DataInlineUnit(false, true, 13)]
    [DataInlineUnit(true, true, 13)]
    [DataInlineUnit(false, false, 1)]
    [DataInlineUnit(true, false, 1)]
    [DataInlineUnit(false, true, 1)]
    [DataInlineUnit(true, true, 1)]
    public async Task Cookies_Should_Require_The_Original_Session_Start_Even_Before_Renewal(
        bool legacy, bool validateEmail, int ageHours)
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var deadline = clock.UtcNow.AddHours(24);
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
            options.Cookie.MaxAge = TimeSpan.FromHours(18);
            options.SlidingExpiration = true;
        });
        await using var provider = services.BuildServiceProvider();
        using var issue = provider.CreateScope();
        var initial = new DefaultHttpContext { RequestServices = issue.ServiceProvider };
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id)], scheme));
        await initial.SignInAsync(scheme, principal, new AuthenticationProperties { IsPersistent = validateEmail });
        var cookie = SetCookieHeaderValue.Parse(initial.Response.Headers.SetCookie.Single()!);
        cookie.MaxAge.Should().Be(TimeSpan.FromHours(18));
        var header = $"{cookie.Name}={cookie.Value}";
        if (legacy)
        {
            var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
            var properties = new AuthenticationProperties { IssuedUtc = clock.UtcNow, ExpiresUtc = deadline };
            header = $"{cookie.Name}={options.TicketDataFormat.Protect(new AuthenticationTicket(principal, properties, scheme))}";
        }

        clock.Advance(TimeSpan.FromHours(ageHours));
        using var renewal = provider.CreateScope();
        var (http, response) = CreateStartableHttpContext(renewal.ServiceProvider);
        http.Request.Headers.Cookie = header;
        (await http.AuthenticateAsync(scheme)).Succeeded.Should().Be(!legacy);
        await response.StartAsync();
        if (legacy || ageHours <= 12)
        {
            http.Response.Headers.SetCookie.Should().BeEmpty();
            return;
        }

        var renewed = SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.Single()!);
        var renewedOptions = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        renewedOptions.Cookie.MaxAge.Should().Be(TimeSpan.FromHours(18));
        renewed.MaxAge.Should().BeNull();
        var renewedTicket = renewedOptions.TicketDataFormat.Unprotect(Uri.UnescapeDataString(renewed.Value.Value!))!;
        renewedTicket.Properties.ExpiresUtc.Should().Be(deadline);
        if (validateEmail) renewed.Expires.Should().Be(renewedTicket.Properties.ExpiresUtc);
        clock.UtcNow = deadline;
        using var expired = provider.CreateScope();
        var (last, lastResponse) = CreateStartableHttpContext(expired.ServiceProvider);
        last.Request.Headers.Cookie = $"{renewed.Name}={renewed.Value}";
        (await last.AuthenticateAsync(scheme)).Succeeded.Should().BeFalse();
        await lastResponse.StartAsync();
        last.Response.Headers.SetCookie.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, true)]
    [DataInlineUnit(true, false)]
    public async Task Sliding_Callback_Should_Not_Reset_The_Session_Deadline_Or_Strict_Restriction(
        bool validateEmail, bool stampRenewal)
    {
        var start = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var deadline = start.AddHours(24);
        var clock = new TestTimeProvider(start);
        var scheme = IdentityConstants.ApplicationScheme;
        var user = new IdentityUser { Id = "user" };
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        var validator = Substitute.For<ISecurityStampValidator>();
        validator.ValidateAsync(Arg.Any<CookieValidatePrincipalContext>()).Returns(call =>
        {
            call.Arg<CookieValidatePrincipalContext>().ShouldRenew = stampRenewal;
            return Task.CompletedTask;
        });
        services.AddSingleton(validator);
        if (validateEmail) services.AddConfirmedEmailAuthentication<IdentityUser>();
        services.AddDrnIdentityMfaPolicies();
        services.ConfigureApplicationCookie(options =>
        {
            options.TimeProvider = clock;
            options.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax;
            options.Events.OnSigningIn = context =>
            {
                context.CookieOptions.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Strict;
                return Task.CompletedTask;
            };
            options.Events.OnCheckSlidingExpiration = context =>
            {
                context.ShouldRenew.Should().BeFalse();
                // Rebuilding the items drops Strict and records this request as a new session.
                var properties = context.Properties;
                properties.Items.Clear();
                IdentityApplicationCookieEvents.RecordSessionStart(properties, clock).Should().Be(clock.UtcNow);
                properties.IssuedUtc = start;
                properties.ExpiresUtc = deadline;
                properties.IsPersistent = true;
                properties.Items["scope"] = "request";
                context.ShouldRenew = !stampRenewal;
                return Task.CompletedTask;
            };
        });
        await using var provider = services.BuildServiceProvider();
        using var issue = provider.CreateScope();
        var initial = new DefaultHttpContext { RequestServices = issue.ServiceProvider };
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id)], scheme));
        var issued = new AuthenticationProperties { IsPersistent = true };
        issued.Items["scope"] = "issued";
        await initial.SignInAsync(scheme, principal, issued);
        var cookie = SetCookieHeaderValue.Parse(initial.Response.Headers.SetCookie.Single()!);

        clock.Advance(TimeSpan.FromHours(1));
        using var renewal = provider.CreateScope();
        var (http, response) = CreateStartableHttpContext(renewal.ServiceProvider);
        http.Request.Headers.Cookie = $"{cookie.Name}={cookie.Value}";
        var result = await http.AuthenticateAsync(scheme);
        result.Succeeded.Should().BeTrue();
        result.Properties!.GetString("scope").Should().Be("request");
        await response.StartAsync();

        var renewed = SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.Single()!);
        renewed.SameSite.Should().Be(Microsoft.Net.Http.Headers.SameSiteMode.Strict);
        renewed.Expires.Should().Be(deadline);
        var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        var ticket = options.TicketDataFormat.Unprotect(Uri.UnescapeDataString(renewed.Value.Value!))!;
        ticket.Properties.IssuedUtc.Should().Be(clock.UtcNow);
        ticket.Properties.ExpiresUtc.Should().Be(deadline);
        IdentityApplicationCookieEvents.RecordSessionStart(ticket.Properties, clock).Should().Be(start);
        IdentityApplicationCookieEvents.RequiresStrictCookie(ticket.Properties).Should().BeTrue();
        if (!stampRenewal) ticket.Properties.GetString("scope").Should().Be("issued");
    }

    [Theory]
    [DataInlineUnit(null, false)]
    [DataInlineUnit(null, true)]
    [DataInlineUnit(8, false)]
    [DataInlineUnit(8, true)]
    public async Task AddDrnIdentityMfaPolicies_Should_Clamp_Issued_Expiry_And_Enforce_Configured_MaxSessionLifetime(
        int? customHours, bool persistent)
    {
        var start = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(start);
        var scheme = IdentityConstants.ApplicationScheme;
        var user = new IdentityUser { Id = "user" };
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        var expectedLifetime = customHours is { } hours ? TimeSpan.FromHours(hours) : IdentityMfaPolicy.DefaultMaxSessionLifetime;
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.AddSingleton(Substitute.For<ISecurityStampValidator>());
        if (customHours is { } configured)
            services.AddDrnIdentityMfaPolicies(TimeSpan.FromHours(configured));
        else
            services.AddDrnIdentityMfaPolicies();
        services.PostConfigure<CookieAuthenticationOptions>(scheme, options => options.EventsType = typeof(CookieAuthenticationEvents));
        services.AddScoped<CookieAuthenticationEvents>();
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        services.ConfigureApplicationCookie(options => options.TimeProvider = clock);
        await using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        options.ExpireTimeSpan.Should().Be(new CookieAuthenticationOptions().ExpireTimeSpan);

        using var signInScope = provider.CreateScope();
        var signInHttp = new DefaultHttpContext { RequestServices = signInScope.ServiceProvider };
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user")], scheme));
        await signInHttp.SignInAsync(scheme, principal, new AuthenticationProperties { IsPersistent = persistent });

        var setCookie = SetCookieHeaderValue.Parse(signInHttp.Response.Headers.SetCookie.Single()!);
        var ticket = options.TicketDataFormat.Unprotect(Uri.UnescapeDataString(setCookie.Value.Value!))!;
        ticket.Properties.ExpiresUtc.Should().Be(start.Add(expectedLifetime));
        if (persistent)
            setCookie.Expires.Should().Be(start.Add(expectedLifetime));
        else
            setCookie.Expires.Should().BeNull();

        clock.Advance(expectedLifetime - TimeSpan.FromMinutes(1));
        using var activeScope = provider.CreateScope();
        var activeHttp = new DefaultHttpContext { RequestServices = activeScope.ServiceProvider };
        var activeValidation = new CookieValidatePrincipalContext(activeHttp,
            new AuthenticationScheme(scheme, null, typeof(CookieAuthenticationHandler)), options, ticket);
        await options.Events.ValidatePrincipal(activeValidation);
        activeValidation.Principal.Should().NotBeNull();

        clock.Advance(TimeSpan.FromMinutes(1));
        using var expiredScope = provider.CreateScope();
        var expiredHttp = new DefaultHttpContext { RequestServices = expiredScope.ServiceProvider };
        var expiredValidation = new CookieValidatePrincipalContext(expiredHttp,
            new AuthenticationScheme(scheme, null, typeof(CookieAuthenticationHandler)), options, ticket);
        await options.Events.ValidatePrincipal(expiredValidation);
        expiredValidation.Principal.Should().BeNull();
    }

    [Theory]
    [DataInlineUnit(null, 1440)]
    [DataInlineUnit(MfaClaimValues.MfaSetupRequired, 5)]
    [DataInlineUnit(MfaClaimValues.MfaInProgress, 5)]
    [DataInlineUnit(MfaClaimValues.MfaInProgress, 2)]
    public async Task Host_SigningIn_Should_Only_Shorten_The_Applicable_Deadline(string? state, int minutes)
    {
        var start = DateTimeOffset.UnixEpoch.AddDays(1);
        var clock = new TestTimeProvider(start);
        var scheme = IdentityConstants.ApplicationScheme;
        var services = new ServiceCollection().AddLogging();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.AddDrnIdentityMfaPolicies();
        services.ConfigureApplicationCookie(options =>
        {
            options.TimeProvider = clock;
            options.Events.OnSigningIn = async context =>
            {
                await Task.Yield();
                context.Properties.ExpiresUtc = minutes == 2 ? start.AddMinutes(2) : start.AddDays(3);
                context.Properties.IsPersistent = true;
                context.Properties.AllowRefresh = true;
                context.CookieOptions.MaxAge = TimeSpan.FromDays(3);
            };
        });
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user")], scheme);
        if (state != null) identity.AddClaim(new Claim(ClaimTypes.AuthenticationMethod, state));
        var properties = state == null ? new AuthenticationProperties() : IdentityMfaPolicy.CreatePartialMfaCookieProperties(clock);

        await http.SignInAsync(scheme, new ClaimsPrincipal(identity), properties);

        var header = SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.Single()!);
        var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        var ticket = options.TicketDataFormat.Unprotect(Uri.UnescapeDataString(header.Value.Value!))!;
        ticket.Properties.ExpiresUtc.Should().Be(start.AddMinutes(minutes));
        header.MaxAge.Should().BeNull();
        if (state == null)
            header.Expires.Should().Be(start.AddDays(1));
        else
        {
            ticket.Properties.AllowRefresh.Should().BeFalse();
            ticket.Properties.IsPersistent.Should().BeFalse();
            header.Expires.Should().BeNull();
        }
    }

    [Fact]
    public void Session_Cap_Should_Reject_Subsecond_Lifetimes()
    {
        Action register = () => new ServiceCollection().AddDrnIdentityMfaPolicies(TimeSpan.FromMilliseconds(999));
        register.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("maxSessionLifetime");
    }

    [Theory]
    [DataInlineUnit(0)]
    [DataInlineUnit(-1)]
    [DataInlineUnit(366)]
    public void AddDrnIdentityMfaPolicies_Should_Reject_Invalid_MaxSessionLifetime(int days)
    {
        var services = new ServiceCollection();
        Action register = () => services.AddDrnIdentityMfaPolicies(TimeSpan.FromDays(days));
        register.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("maxSessionLifetime");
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
        http.Request.Headers.Cookie = IdentityTicket.CookieHeader(options, ticket);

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
        services.AddScoped(_ => new CookieAuthenticationEvents
        {
            OnValidatePrincipal = async context =>
            {
                hostValidations++;
                await SecurityStampValidator.ValidatePrincipalAsync(context);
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
        }
        hostValidations.Should().Be(3);
        await store.Received(confirmedEmailRegistration == "mfa-only" ? 0 : 2)
            .GetEmailConfirmedAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>());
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
