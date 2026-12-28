using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using DRN.Test.Utils.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Session;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using HeaderSameSite = Microsoft.Net.Http.Headers.SameSiteMode;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class MfaRevocationTests
{
    [Theory]
    [DataInline(false, false, false)]
    [DataInline(true, false, false)]
    [DataInline(false, true, false)]
    [DataInline(true, false, true)]
    public async Task Cookie_Restrictions_Should_Survive_Stateless_Renewal_Across_Replicas(
        DrnTestContext context, bool strictAtSignIn, bool strictOnPeer, bool customPeerHandler)
    {
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var clock = new TestTimeProvider(issuedAt);
        var first = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.ConfigureApplicationCookie(options =>
            {
                options.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax;
                options.TimeProvider = clock;
                options.CookieManager = new ChunkingCookieManager { ChunkSize = 600 };
                if (strictAtSignIn)
                    options.Events.OnSigningIn = signIn =>
                    {
                        signIn.CookieOptions.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Strict;
                        return Task.CompletedTask;
                    };
            });
            services.PostConfigure<SecurityStampValidatorOptions>(options =>
            {
                options.TimeProvider = clock;
                options.ValidationInterval = TimeSpan.MaxValue;
            });
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = first.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false, BaseAddress = new Uri("https://localhost") });
        using var scope = first.Services.CreateScope();
        var account = await PageTestHelper.CreateMfaUserAsync(scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>());
        var cancellation = TestContext.Current.CancellationToken;
        var name = ApplicationCookieName(first.Services);
        // Only DRN's handler caps the persistent cookie's expiry during renewal.
        var loginQuery = customPeerHandler ? "?useSessionCookies=true" : "?useCookies=true";
        DateTimeOffset? expectedExpiry = customPeerHandler ? null : issuedAt.AddHours(24);
        var issued = await SignInAsync(client, strictAtSignIn);

        using var peer = first.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.PostConfigure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.FromMinutes(5));
            if (strictOnPeer)
                services.ConfigureApplicationCookie(options => options.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Strict);
            if (customPeerHandler)
            {
                services.PostConfigure<AuthenticationOptions>(options =>
                    options.SchemeMap[IdentityConstants.ApplicationScheme].HandlerType = typeof(DerivedCookieHandler));
                services.ConfigureApplicationCookie(options => options.Events.OnSigningIn = static _ => Task.CompletedTask);
            }
        }));
        using var other = peer.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false, BaseAddress = client.BaseAddress! });
        ApplicationCookieName(peer.Services).Should().Be(name);

        // Send only the protected ticket. The peer renews on stamp validation, then the original host slides it.
        clock.Advance(TimeSpan.FromMinutes(6));
        var renewed = await RenewAsync(other, issued, strictAtSignIn || strictOnPeer || customPeerHandler);
        clock.Advance(TimeSpan.FromHours(13));
        await RenewAsync(client, renewed, strictAtSignIn);
        if (customPeerHandler)
            await SignInAsync(other, strict: true);

        static string ApplicationCookieName(IServiceProvider provider)
        {
            provider.GetRequiredService<IServiceProviderIsService>().IsService(typeof(ISessionStore)).Should().BeFalse();
            var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
            options.SessionStore.Should().BeNull();
            return options.Cookie.Name!;
        }

        async Task<string> SignInAsync(HttpClient replica, bool strict)
        {
            using var login = await replica.PostAsJsonAsync(Get.Endpoint.User.Identity.LoginController.Login.RoutePattern + loginQuery,
                new LoginRequest
                {
                    Email = account.Credentials.EmailAddress, Password = account.Credentials.Password,
                    TwoFactorCode = TotpUtils.GenerateTotpCode(account.AuthenticatorKey, clock.UtcNow)
                }, cancellation);
            return ReadTicket(login, strict);
        }

        async Task<string> RenewAsync(HttpClient replica, string ticket, bool strict)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Get.Endpoint.User.Identity.ManagementController.GetInfo.RoutePattern!);
            request.Headers.Add(HeaderNames.Cookie, ticket);
            using var response = await replica.SendAsync(request, cancellation);
            return ReadTicket(response, strict);
        }

        string ReadTicket(HttpResponseMessage response, bool strict)
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var cookies = SetCookieHeaderValue.ParseList(response.Headers.GetValues(HeaderNames.SetCookie).ToArray());
            var chunks = cookies.Where(cookie => cookie.Name.Value!.StartsWith(name, StringComparison.Ordinal) &&
                                                  !string.IsNullOrEmpty(cookie.Value.Value)).ToArray();
            chunks.Length.Should().BeGreaterThan(1);
            var expected = strict ? HeaderSameSite.Strict : HeaderSameSite.Lax;
            chunks.All(cookie => cookie.Secure && cookie.HttpOnly && cookie.SameSite == expected).Should().BeTrue();
            chunks.All(cookie => cookie.Expires == expectedExpiry).Should().BeTrue();
            return string.Join("; ", chunks.Select(cookie => $"{cookie.Name}={cookie.Value}"));
        }
    }

    private sealed class DerivedCookieHandler(IOptionsMonitor<CookieAuthenticationOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : CookieAuthenticationHandler(options, logger, encoder);

    [Theory]
    [DataInline(false, false, true)]
    [DataInline(true, false, true)]
    [DataInline(false, true, true)]
    [DataInline(true, true, true)]
    [DataInline(false, true, false)]
    [DataInline(true, true, false)]
    public async Task Cookie_Renewal_Should_Check_The_Issued_Generation_With_An_Unchanged_Stamp(
        DrnTestContext context, bool scopedEvents, bool rotateDuringRenewal, bool rebuildPrincipal)
    {
        const string generationClaim = "test-ticket-generation";
        string? currentGeneration = null;
        var validator = Substitute.For<IConfirmedEmailTicketValidator<SampleUser>>();
        validator.IsCurrentAsync(Arg.Any<SampleUser>(), Arg.Any<ClaimsPrincipal>()).Returns(call =>
            call.Arg<ClaimsPrincipal>().FindFirst(generationClaim)?.Value == currentGeneration);
        Func<Task>? rotate = null;
        async Task ValidateAsync(CookieValidatePrincipalContext _)
        {
            if (Interlocked.Exchange(ref rotate, null) is { } rotateOnce) await rotateOnce();
        }

        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton(validator);
            services.Configure<SecurityStampValidatorOptions>(options =>
                options.ValidationInterval = rebuildPrincipal ? TimeSpan.Zero : TimeSpan.MaxValue);
            if (scopedEvents)
            {
                services.AddScoped<CookieAuthenticationEvents>(_ => new CookieAuthenticationEvents
                    { OnValidatePrincipal = ValidateAsync });
                services.ConfigureApplicationCookie(options => options.EventsType = typeof(CookieAuthenticationEvents));
            }
            else
                services.ConfigureApplicationCookie(options => options.Events.OnValidatePrincipal = ValidateAsync);
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<SampleUser>>();
        var (user, _, _) = await PageTestHelper.CreateMfaUserAsync(users);
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var now = DateTimeOffset.UtcNow;
        var properties = new AuthenticationProperties { IssuedUtc = now.AddHours(-2), ExpiresUtc = now.AddHours(1) };

        async Task<string> IssueCookieAsync()
        {
            var principal = await signIn.CreateUserPrincipalAsync(user);
            ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim("amr", "mfa"));
            var ticket = new AuthenticationTicket(principal, properties, IdentityConstants.ApplicationScheme);
            return IdentityTicket.CookieHeader(options, ticket);
        }

        var original = await IssueCookieAsync();
        var stamp = await users.GetSecurityStampAsync(user);
        async Task RotateAsync()
        {
            currentGeneration = Guid.NewGuid().ToString("N");
            (await users.AddClaimAsync(user, new Claim(generationClaim, currentGeneration))).Succeeded.Should().BeTrue();
            (await users.GetSecurityStampAsync(user)).Should().Be(stamp);
        }
        if (rotateDuringRenewal) rotate = RotateAsync;
        else await RotateAsync();

        await AssertSlidingCookieResponseAsync(client, original, options.Cookie.Name!, false);
        await AssertSlidingCookieResponseAsync(client, await IssueCookieAsync(), options.Cookie.Name!, true);
    }

    [Theory]
    [DataInline(false, false)]
    [DataInline(true, false)]
    [DataInline(true, true)]
    public async Task A_Validator_Failure_On_The_Replacement_Principal_Should_Cancel_Cookie_Renewal(
        DrnTestContext context, bool forwardSignIn, bool forwardSignOut)
    {
        const string renewalClaim = "test-renewal";
        const string forwardedScheme = "test-forwarded-cookie";
        var validator = Substitute.For<IConfirmedEmailTicketValidator<SampleUser>>();
        validator.IsCurrentAsync(Arg.Any<SampleUser>(), Arg.Any<ClaimsPrincipal>()).Returns(call =>
            call.Arg<ClaimsPrincipal>().HasClaim(renewalClaim, "true")
                ? Task.FromException<bool>(new InvalidOperationException("Validation store unavailable."))
                : Task.FromResult(true));
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton(validator);
            services.AddAuthentication().AddCookie(forwardedScheme, options => options.Cookie.Name = forwardedScheme);
            services.ConfigureApplicationCookie(options =>
            {
                if (forwardSignIn) options.ForwardSignIn = forwardedScheme;
                if (forwardSignOut) options.ForwardSignOut = forwardedScheme;
                options.Events.OnValidatePrincipal = async cookie =>
                {
                    if (forwardSignIn)
                        await cookie.HttpContext.SignInAsync(cookie.Scheme.Name, new ClaimsPrincipal(new ClaimsIdentity(forwardedScheme)));
                    var renewed = new ClaimsIdentity(cookie.Principal!.Identity!);
                    renewed.AddClaim(new Claim(renewalClaim, "true"));
                    cookie.ReplacePrincipal(new ClaimsPrincipal(renewed));
                    cookie.ShouldRenew = true;
                };
            });
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, _, _) = await PageTestHelper.CreateMfaUserAsync(users);
        var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<SampleUser>>();
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var now = DateTimeOffset.UtcNow;
        var properties = new AuthenticationProperties { IssuedUtc = forwardSignIn ? now.AddHours(-2) : now, ExpiresUtc = now.AddHours(1) };
        var ticket = new AuthenticationTicket(await signIn.CreateUserPrincipalAsync(user), properties, IdentityConstants.ApplicationScheme);
        using var request = new HttpRequestMessage(HttpMethod.Get, Get.Endpoint.User.Identity.ManagementController.GetInfo.RoutePattern);
        request.Headers.Add(HeaderNames.Cookie, IdentityTicket.CookieHeader(options, ticket));

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        IList<SetCookieHeaderValue> cookies = response.Headers.TryGetValues(HeaderNames.SetCookie, out var rawSetCookies)
            ? SetCookieHeaderValue.ParseList(rawSetCookies.ToArray())
            : [];
        cookies.Should().NotContain(cookie => cookie.Name.Value == options.Cookie.Name);
        if (forwardSignIn)
            cookies.Where(cookie => cookie.Name.Value == forwardedScheme).Should().ContainSingle().Which.Value.Value.Should().NotBeNullOrEmpty();
        else
            cookies.Should().BeEmpty();
        await validator.Received(1).IsCurrentAsync(Arg.Any<SampleUser>(), Arg.Is<ClaimsPrincipal>(p => p.HasClaim(renewalClaim, "true")));
    }

    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Partial_Mfa_Login_Should_Expire_After_Five_Minutes_Despite_Activity(
        DrnTestContext context, bool enrolled)
    {
        var issuedAt = DateTimeOffset.UtcNow;
        var clock = new TestTimeProvider(issuedAt);
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, options => options.TimeProvider = clock);
                services.PostConfigure<SecurityStampValidatorOptions>(options =>
                {
                    options.TimeProvider = clock;
                    options.ValidationInterval = TimeSpan.FromMinutes(1);
                });
            }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var credentials = CredentialsProvider.GenerateCredentials();
        if (enrolled)
            await PageTestHelper.CreateMfaUserAsync(manager, credentials);
        else
        {
            var user = await PageTestHelper.CreateConfirmedUserAsync(manager, credentials.EmailAddress, credentials.Password);
            (await manager.GetAuthenticatorKeyAsync(user)).Should().BeNullOrEmpty();
        }

        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Login);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Email"] = credentials.EmailAddress,
            ["Input.Password"] = credentials.Password,
            ["__RequestVerificationToken"] = token
        });
        using var login = await client.PostAsync(Get.Page.User.Login, form);
        var partialPage = enrolled ? Get.Page.User.LoginWith2Fa : Get.Page.User.Management.EnableAuthenticator;
        login.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        login.Headers.Location!.OriginalString.Should().StartWith(partialPage);
        var issued = SetCookieHeaderValue.ParseList(login.Headers.GetValues(HeaderNames.SetCookie).ToArray());
        issued.All(cookie => cookie.SameSite == HeaderSameSite.Strict).Should().BeTrue();

        clock.UtcNow = issuedAt.AddMinutes(4);
        using var active = await client.GetAsync(partialPage);
        active.StatusCode.Should().Be(HttpStatusCode.OK);
        if (!enrolled)
        {
            using var head = new HttpRequestMessage(HttpMethod.Head, partialPage);
            using var preview = await client.SendAsync(head, TestContext.Current.CancellationToken);
            preview.StatusCode.Should().Be(HttpStatusCode.OK);
            var html = await active.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            var start = PageTestHelper.ReadEnrollmentForm(html, partialPage, showsSetupCode: false);
            using var denied = await PageTestHelper.PostFormAsync(client, start.Action, [], "invalid");
            denied.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using (var read = application.Services.CreateScope())
            {
                var reader = read.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
                var pending = await reader.FindByEmailAsync(credentials.EmailAddress);
                string.IsNullOrEmpty(await reader.GetAuthenticatorKeyAsync(pending!)).Should().BeTrue();
            }
            using var started = await PageTestHelper.PostFormAsync(client, start.Action, [], start.AntiforgeryToken);
            started.StatusCode.Should().Be(HttpStatusCode.OK);
            var setup = await started.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            PageTestHelper.ReadEnrollmentForm(setup, partialPage, showsSetupCode: true);
            var renewed = SetCookieHeaderValue.ParseList(started.Headers.GetValues(HeaderNames.SetCookie).ToArray());
            renewed.All(cookie => cookie.SameSite == HeaderSameSite.Strict).Should().BeTrue();
            // Initializing the key rotates the stamp. Its replacement cookie must keep the original deadline.
            using var verify = application.Services.CreateScope();
            var users = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var account = await users.FindByEmailAsync(credentials.EmailAddress);
            string.IsNullOrEmpty(await users.GetAuthenticatorKeyAsync(account!)).Should().BeFalse();
            using var retry = await client.GetAsync(partialPage);
            retry.StatusCode.Should().Be(HttpStatusCode.OK);
            var retryHtml = await retry.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            PageTestHelper.ReadEnrollmentForm(retryHtml, partialPage, showsSetupCode: false);
        }
        clock.UtcNow = issuedAt.AddMinutes(5).AddSeconds(1);
        using var expired = await client.GetAsync(partialPage);
        expired.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        expired.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Login);
    }

    [Theory]
    [DataInline("administrative", true)]
    [DataInline("lockout", false)]
    [DataInline("unconfirm-email", false)]
    [DataInline("enable-factor", true)]
    [DataInline("disable-factor", true)]
    [DataInline("reset-key", true)]
    [DataInline("reset-password", true)]
    [DataInline("regenerate-recovery", false)]
    [DataInline("redeem-recovery", false)]
    public async Task Revocation_Should_Follow_Stamp_Cookie_And_Token_Boundaries(
        DrnTestContext context, string operation, bool rotatesStamp)
    {
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var clock = new TestTimeProvider(issuedAt);
        var interval = TimeSpan.FromMinutes(5);
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.PostConfigure<SecurityStampValidatorOptions>(options =>
                {
                    options.TimeProvider = clock;
                    options.ValidationInterval = interval;
                });
                services.PostConfigure<BearerTokenOptions>(IdentityConstants.BearerScheme, options => options.TimeProvider = clock);
                services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, options => options.TimeProvider = clock);
            }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
        using (var unauthenticated = await client.GetAsync(Get.Endpoint.User.Identity.ManagementController.GetInfo.RoutePattern!))
        {
            using var problem = await ProblemDetailsAssertions.ReadProblemAsync(unauthenticated, 401);
        }
        using var accountScope = application.Services.CreateScope();
        var manager = accountScope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var signIn = accountScope.ServiceProvider.GetRequiredService<SignInManager<SampleUser>>();
        var email = $"revocation-{Guid.NewGuid():N}@example.com";
        var user = new SampleUser { UserName = email, Email = email, EmailConfirmed = true };
        (await manager.CreateAsync(user)).Succeeded.Should().BeTrue();
        (await manager.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
        (await manager.SetTwoFactorEnabledAsync(user, operation != "enable-factor")).Succeeded.Should().BeTrue();
        var recoveryCodes = (await manager.GenerateNewTwoFactorRecoveryCodesAsync(user, 2))!.ToArray();
        var principal = await signIn.CreateUserPrincipalAsync(user);
        ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim("amr", "mfa"));
        var originalStamp = await manager.GetSecurityStampAsync(user);
        var bearer = application.Services.GetRequiredService<IOptionsMonitor<BearerTokenOptions>>().Get(IdentityConstants.BearerScheme);
        var accessExpires = issuedAt.AddMinutes(10);
        var refreshExpires = issuedAt.AddMinutes(30);
        var access = bearer.BearerTokenProtector.Protect(new AuthenticationTicket(principal,
            new AuthenticationProperties { ExpiresUtc = accessExpires }, $"{IdentityConstants.BearerScheme}:AccessToken"));
        var refresh = bearer.RefreshTokenProtector.Protect(new AuthenticationTicket(principal,
            new AuthenticationProperties { ExpiresUtc = refreshExpires }, $"{IdentityConstants.BearerScheme}:RefreshToken"));

        (await AccessStatusAsync(client, access)).Should().Be(HttpStatusCode.OK);
        (await RefreshStatusAsync(client, refresh)).Should().Be(HttpStatusCode.OK);
        (await CookieAcceptedAsync(application.Services, principal, issuedAt)).Should().BeTrue();

        switch (operation)
        {
            case "lockout":
                (await manager.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(5))).Succeeded.Should().BeTrue();
                (await AccessStatusAsync(client, access)).Should().Be(HttpStatusCode.Unauthorized);
                (await RefreshStatusAsync(client, refresh)).Should().Be(HttpStatusCode.Unauthorized);
                (await CookieAcceptedAsync(application.Services, principal, issuedAt)).Should().BeFalse();
                return;
            case "unconfirm-email":
                var cookie = application.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
                    .Get(IdentityConstants.ApplicationScheme);
                var slidingTicket = new AuthenticationTicket(principal, new AuthenticationProperties
                {
                    IssuedUtc = issuedAt.AddMinutes(-31), ExpiresUtc = issuedAt.AddMinutes(29)
                }, IdentityConstants.ApplicationScheme);
                var cookieHeader = IdentityTicket.CookieHeader(cookie, slidingTicket);
                await AssertSlidingCookieResponseAsync(client, cookieHeader, cookie.Cookie.Name!, confirmed: true);
                user.EmailConfirmed = false;
                (await manager.UpdateAsync(user)).Succeeded.Should().BeTrue();
                (await manager.GetSecurityStampAsync(user)).Should().Be(originalStamp);
                (await RefreshStatusAsync(client, refresh)).Should().Be(HttpStatusCode.Unauthorized);
                (await AccessStatusAsync(client, access)).Should().Be(HttpStatusCode.Unauthorized);
                await AssertSlidingCookieResponseAsync(client, cookieHeader, cookie.Cookie.Name!, confirmed: false);
                return;
            case "administrative":
                (await manager.UpdateSecurityStampAsync(user)).Succeeded.Should().BeTrue();
                break;
            case "disable-factor":
                (await manager.SetTwoFactorEnabledAsync(user, false)).Succeeded.Should().BeTrue();
                break;
            case "enable-factor":
                (await manager.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();
                break;
            case "reset-key":
                (await manager.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
                break;
            case "reset-password":
                var reset = await manager.GeneratePasswordResetTokenAsync(user);
                (await manager.ResetPasswordAsync(user, reset, CredentialsProvider.GenerateCredentials().Password)).Succeeded.Should().BeTrue();
                break;
            case "regenerate-recovery":
                (await manager.GenerateNewTwoFactorRecoveryCodesAsync(user, 2)).Should().NotBeNull();
                break;
            case "redeem-recovery":
                (await manager.RedeemTwoFactorRecoveryCodeAsync(user, recoveryCodes[0])).Succeeded.Should().BeTrue();
                (await manager.RedeemTwoFactorRecoveryCodeAsync(user, recoveryCodes[0])).Succeeded.Should().BeFalse();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation));
        }

        var stampChanged = originalStamp != await manager.GetSecurityStampAsync(user);
        stampChanged.Should().Be(rotatesStamp);
        (await RefreshStatusAsync(client, refresh)).Should().Be(rotatesStamp ? HttpStatusCode.Unauthorized : HttpStatusCode.OK);

        // DRN checks the existing account on every request, even before Identity rebuilds claims.
        clock.UtcNow = issuedAt + interval;
        (await CookieAcceptedAsync(application.Services, principal, issuedAt)).Should().Be(!rotatesStamp);
        clock.UtcNow = clock.UtcNow.AddTicks(1);
        (await CookieAcceptedAsync(application.Services, principal, issuedAt)).Should().Be(!rotatesStamp);

        clock.UtcNow = accessExpires.AddSeconds(-1);
        (await AccessStatusAsync(client, access)).Should().Be(rotatesStamp ? HttpStatusCode.Unauthorized : HttpStatusCode.OK);
        clock.UtcNow = accessExpires;
        (await AccessStatusAsync(client, access)).Should().Be(HttpStatusCode.Unauthorized);
        clock.UtcNow = refreshExpires;
        (await RefreshStatusAsync(client, refresh)).Should().Be(HttpStatusCode.Unauthorized);
    }

    private static async Task AssertSlidingCookieResponseAsync(HttpClient client, string cookieHeader, string cookieName, bool confirmed)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Get.Endpoint.User.Identity.ManagementController.GetInfo.RoutePattern!);
        request.Headers.Add(HeaderNames.Cookie, cookieHeader);
        using var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(confirmed ? HttpStatusCode.OK : HttpStatusCode.Unauthorized);
        var cookies = SetCookieHeaderValue.ParseList(response.Headers.GetValues(HeaderNames.SetCookie).ToArray());
        cookies.Single(cookie => cookie.Name.Value == cookieName).SameSite.Should().Be(HeaderSameSite.Strict);
        var applicationCookieHasValue = cookies.Where(cookie => cookie.Name.Value == cookieName)
            .Select(cookie => !string.IsNullOrEmpty(cookie.Value.Value));
        applicationCookieHasValue.Should().Equal(confirmed);
    }

    private static async Task<HttpStatusCode> AccessStatusAsync(HttpClient client, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Get.Endpoint.User.Identity.ManagementController.GetInfo.RoutePattern!);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            using var problem = await ProblemDetailsAssertions.ReadProblemAsync(response, (int)response.StatusCode);
        }
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> RefreshStatusAsync(HttpClient client, string token)
    {
        using var response = await client.PostAsJsonAsync(Get.Endpoint.User.Identity.LoginController.Refresh.RoutePattern!,
            new RefreshRequest { RefreshToken = token });
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Headers.WwwAuthenticate.Should().Contain(value => value.Scheme == "Bearer");
            using var problem = await ProblemDetailsAssertions.ReadProblemAsync(response, 401);
        }
        return response.StatusCode;
    }

    private static async Task<bool> CookieAcceptedAsync(IServiceProvider services, ClaimsPrincipal principal, DateTimeOffset issuedAt)
    {
        using var scope = services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        accessor.HttpContext = http;
        try
        {
            var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
                .Get(IdentityConstants.ApplicationScheme);
            var ticket = new AuthenticationTicket(principal, new AuthenticationProperties
            {
                IssuedUtc = issuedAt, ExpiresUtc = issuedAt.AddHours(1)
            }, IdentityConstants.ApplicationScheme);
            http.Request.Headers.Cookie = IdentityTicket.CookieHeader(options, ticket);
            var result = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
            return result.Succeeded;
        }
        finally
        {
            accessor.HttpContext = previous;
        }
    }

}
