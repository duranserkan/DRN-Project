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

public class ConfirmedEmailAuthenticationTests
{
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
            var validation = new CookieValidatePrincipalContext(http, scheme, options, ticket);

            await options.Events.ValidatePrincipal(validation);

            await validator.Received(1).ValidateAsync(validation);
            (validation.Principal == null).Should().Be(reject);
        }
        callbacks.Should().Be(reject ? 0 : 2);
    }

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

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Startup_Should_Reject_Replacement_Cookie_Events_After_Both_Registrations(bool useScopedEvents)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        services.AddDrnIdentityMfaPolicies();
        services.AddScoped<CookieAuthenticationEvents>();
        services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, options =>
        {
            if (useScopedEvents) options.EventsType = typeof(CookieAuthenticationEvents);
            else options.Events = new CookieAuthenticationEvents();
        });
        using var provider = services.BuildServiceProvider();

        Func<Task> validate = () => provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(CancellationToken.None);

        var failure = (await validate.Should().ThrowAsync<OptionsValidationException>()).Which;
        failure.OptionsName.Should().Be(IdentityConstants.ApplicationScheme);
        failure.Failures.Should().Contain(message => message.Contains("Fixed MFA expiry"));
        failure.Failures.Should().Contain(message => message.Contains("Confirmed email authentication"));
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

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Duplicate_Registration_Should_Keep_Cookie_Validation_Idempotent_And_Handle_Null_Events(bool nullEvents)
    {
        var user = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        var validator = Substitute.For<IConfirmedEmailTicketValidator<IdentityUser>>();
        validator.IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>()).Returns(true);
        var hostValidations = 0;

        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store).AddSingleton(validator);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.ConfigureApplicationCookie(options =>
        {
            if (nullEvents)
                options.Events = null!;
            else
                options.Events.OnValidatePrincipal = _ =>
                {
                    hostValidations++;
                    return Task.CompletedTask;
                };
        });
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();

        var scheme = IdentityConstants.ApplicationScheme;
        var postConfigures = provider.GetServices<IPostConfigureOptions<CookieAuthenticationOptions>>().ToArray();
        var cookieOptions = new CookieAuthenticationOptions();
        foreach (var postConfigure in postConfigures) postConfigure.PostConfigure(scheme, cookieOptions);
        var wrappedEvents = cookieOptions.Events;
        foreach (var postConfigure in postConfigures) postConfigure.PostConfigure(scheme, cookieOptions);
        cookieOptions.Events.Should().BeSameAs(wrappedEvents);

        using var scope = provider.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id)], scheme));
        var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        var ticket = new AuthenticationTicket(principal,
            new AuthenticationProperties { IssuedUtc = DateTimeOffset.UtcNow, ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) }, scheme);
        http.Request.Headers.Cookie = $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";

        var result = await http.AuthenticateAsync(scheme);

        result.Succeeded.Should().BeTrue();
        hostValidations.Should().Be(nullEvents ? 0 : 1);
        await validator.Received(1).IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>());
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Changing_The_Principal_Between_Registrations_Should_Still_Check_The_Issued_Cookie(bool mutateInPlace)
    {
        var user = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        var validator = Substitute.For<IConfirmedEmailTicketValidator<IdentityUser>>();
        validator.IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>()).Returns(call => call.Arg<ClaimsPrincipal>().HasClaim("generation", "current"));
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store).AddSingleton(validator);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, options =>
        {
            options.SlidingExpiration = false;
            options.Events.OnValidatePrincipal = context =>
            {
                var replacement = mutateInPlace ? context.Principal! : context.Principal!.Clone();
                ((ClaimsIdentity)replacement.Identity!).AddClaim(new Claim("generation", "current"));
                if (!mutateInPlace) context.ReplacePrincipal(replacement);
                return Task.CompletedTask;
            };
        });
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var http = CreateCookieRequest(scope.ServiceProvider, user.Id, TimeSpan.FromMinutes(1));

        var result = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);

        result.Succeeded.Should().BeFalse();
        await validator.Received(1).IsCurrentAsync(user, Arg.Is<ClaimsPrincipal>(p => !p.HasClaim("generation", "current")));
    }

    [Theory]
    [DataInlineUnit("ForwardAuthenticate", false)]
    [DataInlineUnit("ForwardDefault", false)]
    [DataInlineUnit("ForwardDefaultSelector", false)]
    [DataInlineUnit("ForwardSignIn", true)]
    [DataInlineUnit("ForwardSignOut", true)]
    public async Task Startup_Should_Reject_Application_Authenticate_Forwarding_While_Allowing_SignIn_And_SignOut_Forwarding(
        string forwardingMode, bool valid)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        services.ConfigureApplicationCookie(options =>
        {
            switch (forwardingMode)
            {
                case "ForwardAuthenticate":
                    options.ForwardAuthenticate = "External";
                    break;
                case "ForwardDefault":
                    options.ForwardDefault = "External";
                    break;
                case "ForwardDefaultSelector":
                    options.ForwardDefaultSelector = _ => "External";
                    break;
                case "ForwardSignIn":
                    options.ForwardSignIn = "External";
                    break;
                case "ForwardSignOut":
                    options.ForwardSignOut = "External";
                    break;
            }
        });
        await using var provider = services.BuildServiceProvider();

        Func<Task> validate = () => provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(CancellationToken.None);
        if (valid)
            await validate.Should().NotThrowAsync();
        else
            await validate.Should().ThrowAsync<OptionsValidationException>()
                .WithMessage("*ForwardAuthenticate*ForwardDefault*ForwardDefaultSelector*");
    }

    [Fact]
    public async Task InPlace_Claim_Property_Mutation_Should_Still_Validate_Original_Issued_Properties()
    {
        var user = new IdentityUser();
        var store = Substitute.For<IUserEmailStore<IdentityUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        var validator = Substitute.For<IConfirmedEmailTicketValidator<IdentityUser>>();
        validator.IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>()).Returns(call =>
            call.Arg<ClaimsPrincipal>().FindFirst(ClaimTypes.NameIdentifier)?.Properties.TryGetValue("state", out var state) == true &&
            state == "current");
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(store).AddSingleton(validator);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.ConfigureApplicationCookie(options =>
        {
            options.SlidingExpiration = false;
            options.Events.OnValidatePrincipal = context =>
            {
                context.Principal!.FindFirst(ClaimTypes.NameIdentifier)!.Properties["state"] = "current";
                return Task.CompletedTask;
            };
        });
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var subject = new Claim(ClaimTypes.NameIdentifier, user.Id);
        subject.Properties["state"] = "revoked";
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([subject], IdentityConstants.ApplicationScheme)),
            new AuthenticationProperties { IssuedUtc = DateTimeOffset.UtcNow.AddMinutes(-1), ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(9) },
            IdentityConstants.ApplicationScheme);
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";

        var result = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);

        result.Succeeded.Should().BeFalse();
        await validator.Received(1).IsCurrentAsync(user, Arg.Is<ClaimsPrincipal>(p =>
            p.FindFirst(ClaimTypes.NameIdentifier)!.Properties["state"] == "revoked"));
    }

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
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Host_Rejection_During_Sliding_Renewal_Should_Avoid_Premature_Renewal_And_Respect_Host_SignOut(bool hostSignsOut)
    {
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(Substitute.For<IUserEmailStore<IdentityUser>>());
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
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
                cookie.RejectPrincipal();
                if (hostSignsOut) await cookie.HttpContext.SignOutAsync(cookie.Scheme.Name);
            };
        });
        services.AddConfirmedEmailAuthentication<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var (http, response) = CreateStartableCookieRequest(scope.ServiceProvider, "rejected", TimeSpan.FromMinutes(9));

        (await http.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Succeeded.Should().BeFalse();
        await response.StartAsync();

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
    [DataInlineUnit(false, false)]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(true, true)]
    public async Task Forced_Browser_SignOut_Should_Remove_The_Local_Session_And_Auxiliary_Cookies(bool forward, bool serverSession)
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
        services.AddIdentityApiEndpoints<IdentityUser>();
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

        await IdentityMfaPolicy.SignOutBrowserAsync(http, manager);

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

    private static DefaultHttpContext CreateCookieRequest(IServiceProvider services, string userId, TimeSpan age) =>
        CreateStartableCookieRequest(services, userId, age).Http;

    private static (DefaultHttpContext Http, StartableHttpResponseFeature Response) CreateStartableCookieRequest(
        IServiceProvider services, string userId, TimeSpan age, bool persistent = false)
    {
        var scheme = IdentityConstants.ApplicationScheme;
        var options = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId)], scheme));
        var issued = (options.TimeProvider ?? TimeProvider.System).GetUtcNow() - age;
        var ticket = new AuthenticationTicket(principal,
            new AuthenticationProperties { IssuedUtc = issued, ExpiresUtc = issued.AddMinutes(10), IsPersistent = persistent }, scheme);
        var (http, response) = CreateStartableHttpContext(services);
        http.Request.Headers.Cookie = $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";
        return (http, response);
    }

    private static (DefaultHttpContext Http, StartableHttpResponseFeature Response) CreateStartableHttpContext(IServiceProvider services)
    {
        var http = new DefaultHttpContext { RequestServices = services };
        var response = new StartableHttpResponseFeature();
        http.Features.Set<IHttpResponseFeature>(response);
        return (http, response);
    }

    private sealed class StartableHttpResponseFeature : HttpResponseFeature
    {
        private readonly List<(Func<object, Task> Callback, object State)> _onStarting = [];
        private bool _started;

        public override bool HasStarted => _started;

        public override void OnStarting(Func<object, Task> callback, object state)
        {
            if (_started) throw new InvalidOperationException("The response has already started.");
            _onStarting.Add((callback, state));
        }

        public async Task StartAsync()
        {
            if (_started)
                return;

            for (var index = _onStarting.Count - 1; index >= 0; index--)
            {
                var (callback, state) = _onStarting[index];
                await callback(state);
            }

            _started = true;
        }
    }

    private sealed class SignOutTracker
    {
        public int Count { get; set; }
    }

    private sealed class TrackingSignOutHandler(SignOutTracker tracker) : IAuthenticationSignOutHandler
    {
        public Task InitializeAsync(AuthenticationScheme scheme, HttpContext context) => Task.CompletedTask;
        public Task<AuthenticateResult> AuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
        public Task ChallengeAsync(AuthenticationProperties? properties) => Task.CompletedTask;
        public Task ForbidAsync(AuthenticationProperties? properties) => Task.CompletedTask;

        public Task SignOutAsync(AuthenticationProperties? properties)
        {
            tracker.Count++;
            return Task.CompletedTask;
        }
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
        var ticket = new AuthenticationTicket(principal,
            new AuthenticationProperties { IssuedUtc = DateTimeOffset.UtcNow, ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) }, scheme);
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
