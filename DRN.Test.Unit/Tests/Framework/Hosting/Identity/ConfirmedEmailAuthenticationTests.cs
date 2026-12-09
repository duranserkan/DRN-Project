using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public class ConfirmedEmailAuthenticationTests
{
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
        var hostValidations = 0;
        services.AddScoped(_ => new CookieAuthenticationEvents
        {
            OnValidatePrincipal = context =>
            {
                hostValidations++;
                context.ShouldRenew = true;
                return Task.CompletedTask;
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
        foreach (var restricted in new[] { true, false })
        {
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user")], scheme.Name);
            if (restricted) identity.AddClaim(new Claim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaInProgress));
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), new AuthenticationProperties { AllowRefresh = false }, scheme.Name);
            var validation = new CookieValidatePrincipalContext(http, scheme, options, ticket);

            await options.Events.ValidatePrincipal(validation);

            validation.ShouldRenew.Should().Be(!restricted);
            (http.Features.Get<IssuedCookie<IdentityUser>>() != null).Should().Be(confirmedEmailRegistration != "mfa-only");
        }
        hostValidations.Should().Be(2);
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
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) }, scheme);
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
        var http = CreateCookieRequest(scope.ServiceProvider, user.Id, TimeSpan.FromMinutes(renewalDue ? 9 : 1));

        var authenticate = () => http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        (await authenticate.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        http.Response.Headers.SetCookie.Should().BeEmpty();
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
        var http = CreateCookieRequest(scope.ServiceProvider, "rejected", TimeSpan.FromMinutes(9));

        (await http.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Succeeded.Should().BeFalse();

        signOuts.Should().Be(hostSignsOut ? 1 : 0);
        if (hostSignsOut) AssertApplicationCookieDeleted(http);
        else http.Response.Headers.SetCookie.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Sliding_Renewal_Should_Skip_Ticket_Removal_Without_SignOut_And_Propagate_Single_Removal_Failure(bool hostSignsOut)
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

        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<IdentityUser>>(Substitute.For<IUserEmailStore<IdentityUser>>());
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<IdentityUser>();
        services.ConfigureApplicationCookie(options =>
        {
            options.SessionStore = ticketStore;
            options.SlidingExpiration = true;
            options.Events.OnValidatePrincipal = async cookie =>
            {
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
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = $"{sessionCookie.Name}={sessionCookie.Value}";

        if (!hostSignsOut)
        {
            (await http.AuthenticateAsync(scheme)).Succeeded.Should().BeFalse();
            http.Response.Headers.SetCookie.Should().BeEmpty();
            await ticketStore.DidNotReceiveWithAnyArgs().RemoveAsync(default!, default!, default);
            return;
        }

        var authenticate = () => http.AuthenticateAsync(scheme);

        (await authenticate.Should().ThrowAsync<IOException>()).Which.Should().BeSameAs(failure);
        await ticketStore.Received(1).RemoveAsync(sessionKey, http, Arg.Any<CancellationToken>());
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
        var http = CreateCookieRequest(scope.ServiceProvider, user.Id, TimeSpan.FromMinutes(9));

        (await http.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Succeeded.Should().BeFalse();

        signOuts.Should().Be(1);
        AssertApplicationCookieDeleted(http);
    }

    private static void AssertApplicationCookieDeleted(HttpContext http)
    {
        var options = http.RequestServices.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var deleted = SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.ToArray().Should().ContainSingle().Which);
        deleted.Name.Value.Should().Be(options.Cookie.Name);
        (deleted.Expires < DateTimeOffset.UtcNow || deleted.MaxAge < TimeSpan.Zero).Should().BeTrue();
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

    private static DefaultHttpContext CreateCookieRequest(IServiceProvider services, string userId, TimeSpan age)
    {
        var scheme = IdentityConstants.ApplicationScheme;
        var options = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId)], scheme));
        var issued = DateTimeOffset.UtcNow - age;
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties { IssuedUtc = issued, ExpiresUtc = issued.AddMinutes(10) }, scheme);
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Headers.Cookie = $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";
        return http;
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
