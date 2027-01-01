using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Sample.Domain.SampleIdentity.Users;

namespace DRN.Test.Integration.Tests.Sample.Pages;

public class InitialSetupTests
{
    [Theory]
    [DataInline]
    public async Task Initial_Admin_Generation_Should_Invalidate_Previous_Tickets_Without_A_Stamp_Change(DrnTestContext context)
    {
        var application = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<SampleProgram>();
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<SampleUser>>();
        var (user, _, _) = await PageTestHelper.CreateMfaUserAsync(users);
        var original = await signIn.CreateUserPrincipalAsync(user);
        var stamp = await users.GetSecurityStampAsync(user);

        var generation = new Claim(UserClaims.InitialAdminCredentialGeneration, Guid.NewGuid().ToString("N"));
        (await users.AddClaimAsync(user, generation)).Succeeded.Should().BeTrue();
        (await users.GetSecurityStampAsync(user)).Should().Be(stamp);
        using var previous = application.Services.CreateScope();
        await AssertPreviousTicketsAsync(previous.ServiceProvider, original, false);
        using var current = application.Services.CreateScope();
        await AssertPreviousTicketsAsync(current.ServiceProvider, await signIn.CreateUserPrincipalAsync(user), true);
    }

    [Theory]
    [DataInline(false, false)]
    [DataInline(true, false)]
    [DataInline(false, true)]
    public async Task Setup_Should_Protect_Existing_Credentials_And_Acknowledge_Every_Valid_Address(
        DrnTestContext context, bool alreadyConfirmed, bool legacyGrant)
    {
        var credentials = CredentialsProvider.GenerateCredentials();
        context.AddToConfiguration("Identity:InitialSystemAdminEmail", legacyGrant ? "" : credentials.EmailAddress);
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var cancellationToken = TestContext.Current.CancellationToken;
        var setupCode = PageTestHelper.CaptureResetCode(sender, credentials.EmailAddress);
        var confirmationLink = PageTestHelper.CaptureConfirmationLink(sender, credentials.EmailAddress);
        var app = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services => PageTestHelper.AddStubEmailSender(services, sender)));
        await InitialSetupDatabase.PrepareAsync(context, app, grantsAdmin: legacyGrant);
        using var client = app.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        string previousConfirmation;
        ClaimsPrincipal previousPrincipal;
        using (var seed = app.Services.CreateScope())
        {
            var users = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var account = new SampleUser { Email = credentials.EmailAddress, UserName = credentials.EmailAddress, EmailConfirmed = alreadyConfirmed };
            (await users.CreateAsync(account, credentials.Password)).Succeeded.Should().BeTrue();
            (await users.ResetAuthenticatorKeyAsync(account)).Succeeded.Should().BeTrue();
            (await users.SetTwoFactorEnabledAsync(account, true)).Succeeded.Should().BeTrue();
            await users.GenerateNewTwoFactorRecoveryCodesAsync(account, 1);
            (await users.AddLoginAsync(account, new UserLoginInfo("legacy", Guid.NewGuid().ToString("N"), "Legacy"))).Succeeded.Should().BeTrue();
            if (legacyGrant)
                await seed.ServiceProvider.GetRequiredService<IUserAdminRepository>().GrantInitialSystemAdminAsync(account);
            previousPrincipal = await seed.ServiceProvider.GetRequiredService<SignInManager<SampleUser>>().CreateUserPrincipalAsync(account);
            var token = await users.GenerateEmailConfirmationTokenAsync(account);
            previousConfirmation = $"{Get.Endpoint.User.Identity.RegisterController.ConfirmEmail.RoutePattern}?userId={account.Id}&code={WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token))}";
            if (!alreadyConfirmed)
            {
                const string changedEmail = "new-address@example.test";
                var changeToken = await users.GenerateChangeEmailTokenAsync(account, changedEmail);
                var url = QueryHelpers.AddQueryString(Get.Endpoint.User.Identity.RegisterController.ConfirmEmail.RoutePattern!, new Dictionary<string, string?>
                {
                    ["userId"] = account.Id, ["code"] = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(changeToken)), ["changedEmail"] = changedEmail
                });
                using var change = await PageTestHelper.ConfirmEmailAsync(client, url);
                change.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            }
        }

        if (!legacyGrant)
        {
            foreach (var email in new[] { "unrelated@example.test", credentials.EmailAddress })
            {
                using var submitted = await PageTestHelper.PostFormAsync(client, Get.Page.System.Setup, new() { ["Email"] = email });
                submitted.StatusCode.Should().Be(HttpStatusCode.SeeOther);
                submitted.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Login);
                using var acknowledgement = await client.GetAsync(submitted.Headers.Location, cancellationToken);
                (await acknowledgement.Content.ReadAsStringAsync(cancellationToken)).Should().Contain(
                    "If setup instructions are available for this address, follow the link in your email to continue.");
            }
            await (alreadyConfirmed ? setupCode : confirmationLink).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }
        await sender.Received(alreadyConfirmed ? 1 : 0).SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), credentials.EmailAddress, Arg.Any<string>());

        await using (app)
        {
            using var confirmation = await PageTestHelper.ConfirmEmailAsync(client, previousConfirmation);
            confirmation.StatusCode.Should().Be(alreadyConfirmed ? HttpStatusCode.Unauthorized : HttpStatusCode.OK);
            using var scope = app.Services.CreateScope();
            var manager = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var user = (await manager.FindByEmailAsync(credentials.EmailAddress))!;
            (await manager.IsEmailConfirmedAsync(user)).Should().BeTrue();
            (await manager.CheckPasswordAsync(user, credentials.Password)).Should().Be(alreadyConfirmed);
            (await manager.GetTwoFactorEnabledAsync(user)).Should().Be(alreadyConfirmed);
            (await manager.GetAuthenticatorKeyAsync(user) != null).Should().Be(alreadyConfirmed);
            (await manager.CountRecoveryCodesAsync(user)).Should().Be(alreadyConfirmed ? 1 : 0);
            (await manager.GetLoginsAsync(user)).Count.Should().Be(alreadyConfirmed ? 1 : 0);
            await AssertPreviousTicketsAsync(scope.ServiceProvider, previousPrincipal, alreadyConfirmed);
            if (!alreadyConfirmed)
            {
                await setupCode.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
                using var replay = await PageTestHelper.ConfirmEmailAsync(client, previousConfirmation);
                replay.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            }
            if (!legacyGrant) await InitialSetupDatabase.AssertUnclaimedAsync(app.Services);
        }
        await sender.Received(1).SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), credentials.EmailAddress, Arg.Any<string>());
        await sender.Received(alreadyConfirmed || legacyGrant ? 0 : 1).SendConfirmationLinkAsync(Arg.Any<SampleUser>(), credentials.EmailAddress, Arg.Any<string>());
        await sender.DidNotReceive().SendPasswordResetCodeAsync(Arg.Any<SampleUser>(), "unrelated@example.test", Arg.Any<string>());
        await sender.DidNotReceive().SendConfirmationLinkAsync(Arg.Any<SampleUser>(), "unrelated@example.test", Arg.Any<string>());
    }

    private static async Task AssertPreviousTicketsAsync(IServiceProvider services, ClaimsPrincipal principal, bool stillCurrent)
    {
        var http = new DefaultHttpContext { RequestServices = services };
        var properties = new AuthenticationProperties { IssuedUtc = DateTimeOffset.UtcNow, ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) };
        var bearer = services.GetRequiredService<IOptionsMonitor<BearerTokenOptions>>().Get(IdentityConstants.BearerScheme);
        var access = bearer.BearerTokenProtector.Protect(new AuthenticationTicket(principal, properties, IdentityConstants.BearerScheme));
        http.Request.Headers.Authorization = $"Bearer {access}";
        var cookies = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        // Issue and validate on separate requests so authentication handlers cannot reuse a cached result.
        using var issuingScope = services.CreateScope();
        var issue = new DefaultHttpContext { RequestServices = issuingScope.ServiceProvider, Request = { Scheme = "https" } };
        await issue.SignInAsync(IdentityConstants.ApplicationScheme, principal);
        var issued = issue.Response.GetTypedHeaders().SetCookie
            .Single(cookie => cookie.Name.Value == cookies.Cookie.Name);
        http.Request.Headers.Cookie = $"{issued.Name}={issued.Value}";
        (await http.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Succeeded.Should().Be(stillCurrent);
        (await http.AuthenticateAsync(IdentityConstants.BearerScheme)).Succeeded.Should().Be(stillCurrent);
    }

    [Theory]
    [DataInline(false, true, true)]
    [DataInline(false, true, false)]
    [DataInline(false, false, true)]
    [DataInline(true, true, true)]
    public async Task First_Admin_Is_Granted_Once_On_Confirmed_Mfa_Sign_In(DrnTestContext context, bool requirePhone,
        bool configured, bool useCookies)
    {
        context.AddToConfiguration("Identity:RequireConfirmedPhoneNumber", requirePhone.ToString());
        var credentials = CredentialsProvider.GenerateCredentials();
        context.AddToConfiguration("Identity:InitialSystemAdminEmail", configured ? $" {credentials.EmailAddress} " : "");
        var clock = new MfaTestClock();
        var submittedEmail = configured ? credentials.EmailAddress.ToUpperInvariant() : credentials.EmailAddress;
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var confirmation = PageTestHelper.CaptureConfirmationLink(sender, credentials.EmailAddress);
        var setup = PageTestHelper.CaptureResetCode(sender, credentials.EmailAddress);
        var app = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services =>
            {
                PageTestHelper.AddStubEmailSender(services, sender);
                clock.Register(services);
                if (useCookies)
                    services.PostConfigure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero);
            }));
        var grantsAdmin = configured && !requirePhone;
        await InitialSetupDatabase.PrepareAsync(context, app, grantsAdmin);
        using var client = app.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        var identity = Get.Endpoint.User.Identity;
        var loginUrl = identity.LoginController.Login.RoutePattern + "?useCookies=true";
        if (configured && useCookies && !requirePhone)
        {
            using var existing = app.Services.CreateScope();
            var existingUsers = existing.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var (otherUser, _, _) = await PageTestHelper.CreateMfaUserAsync(existingUsers);
            var changeToken = await existingUsers.GenerateChangeEmailTokenAsync(otherUser, credentials.EmailAddress);
            var url = QueryHelpers.AddQueryString(identity.RegisterController.ConfirmEmail.RoutePattern!, new Dictionary<string, string?>
            {
                ["userId"] = otherUser.Id, ["code"] = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(changeToken)),
                ["changedEmail"] = credentials.EmailAddress
            });
            using var change = await PageTestHelper.ConfirmEmailAsync(client, url);
            change.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await existingUsers.FindByEmailAsync(credentials.EmailAddress)).Should().BeNull();
        }
        if (configured && useCookies)
        {
            var page = requirePhone ? Get.Page.User.Register : Get.Page.System.Setup;
            using var registered = await PageTestHelper.PostFormAsync(client, page, new()
            {
                [requirePhone ? "Input.Email" : "Email"] = submittedEmail
            });
            registered.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            registered.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Login);
        }
        else
        {
            using var registered = await client.PostAsJsonAsync(identity.RegisterController.Register.RoutePattern,
                new RegisterEmailRequest { Email = submittedEmail });
            registered.StatusCode.Should().Be(HttpStatusCode.OK);
        }
        var login = new LoginRequest { Email = credentials.EmailAddress, Password = credentials.Password };
        using var unconfirmed = await client.PostAsJsonAsync(loginUrl, login);
        unconfirmed.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var confirmationLink = await confirmation.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        using var confirmed = await PageTestHelper.ConfirmEmailAsync(client, new Uri(WebUtility.HtmlDecode(confirmationLink)).PathAndQuery);
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        var resetCode = await setup.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        resetCode.Should().NotBeNullOrEmpty();
        using var previous = await client.PostAsJsonAsync(loginUrl, login);
        previous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        login = new LoginRequest { Email = credentials.EmailAddress, Password = CredentialsProvider.GenerateCredentials().Password };
        using var reset = await client.PostAsJsonAsync(identity.PasswordController.Reset.RoutePattern,
            new ResetPasswordRequest { Email = login.Email, ResetCode = resetCode, NewPassword = login.Password });
        reset.StatusCode.Should().Be(HttpStatusCode.OK);

        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        (await users.GetUsersInRoleAsync(UserRoles.SystemAdmin)).Should().BeEmpty();
        using var beginEnrollment = await client.PostAsJsonAsync(loginUrl, login);
        if (requirePhone)
        {
            beginEnrollment.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await users.GetUsersInRoleAsync(UserRoles.SystemAdmin)).Should().BeEmpty();
            await InitialSetupDatabase.AssertUnclaimedAsync(app.Services);
            return;
        }
        beginEnrollment.StatusCode.Should().Be(HttpStatusCode.OK);

        var factorUrl = identity.ManagementController.TwoFactorAuth.RoutePattern;
        using var missingToken = await client.PostAsJsonAsync(factorUrl, new TwoFactorRequest());
        missingToken.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Add("RequestVerificationToken", "invalid");
        using var invalidToken = await client.PostAsJsonAsync(factorUrl, new TwoFactorRequest());
        invalidToken.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        client.DefaultRequestHeaders.Add("RequestVerificationToken", await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Logout));
        using var factor = await client.PostAsJsonAsync(factorUrl, new TwoFactorRequest());
        factor.EnsureSuccessStatusCode();
        var key = (await factor.Content.ReadFromJsonAsync<TwoFactorResponse>())!.SharedKey;
        using var enrolled = await client.PostAsJsonAsync(factorUrl,
            new TwoFactorRequest { Enable = true, TwoFactorCode = clock.Next(key) });
        enrolled.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        var (_, otherCredentials, otherKey) = await PageTestHelper.CreateMfaUserAsync(users);
        using var other = app.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        using var otherLogin = await other.PostAsJsonAsync(loginUrl, new LoginRequest
        {
            Email = otherCredentials.EmailAddress, Password = otherCredentials.Password, TwoFactorCode = clock.Next(otherKey)
        });
        otherLogin.StatusCode.Should().Be(HttpStatusCode.OK);
        (await users.GetUsersInRoleAsync(UserRoles.SystemAdmin)).Should().BeEmpty();

        var mfaLogin = new LoginRequest
        {
            Email = credentials.EmailAddress, Password = login.Password, TwoFactorCode = clock.Next(key)
        };
        var finalLoginUrl = useCookies ? loginUrl : identity.LoginController.Login.RoutePattern!;
        using var signedIn = await client.PostAsJsonAsync(finalLoginUrl, mfaLogin);
        signedIn.EnsureSuccessStatusCode();
        (await TicketHasAdminRoleAsync(signedIn, app.Services, useCookies)).Should().Be(configured);
        if (!configured)
        {
            (await users.GetUsersInRoleAsync(UserRoles.SystemAdmin)).Should().BeEmpty();
            await InitialSetupDatabase.AssertUnclaimedAsync(app.Services);
            return;
        }
        (await users.GetUsersInRoleAsync(UserRoles.SystemAdmin)).Should().ContainSingle().Which.Email.Should().Be(credentials.EmailAddress);
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var role = await roles.FindByNameAsync(UserRoles.SystemAdmin);
        (await roles.DeleteAsync(role!)).Succeeded.Should().BeTrue();

        using var laterSignIn = await client.PostAsJsonAsync(finalLoginUrl, new LoginRequest
        {
            Email = credentials.EmailAddress, Password = login.Password, TwoFactorCode = clock.Next(key)
        });
        laterSignIn.EnsureSuccessStatusCode();
        (await TicketHasAdminRoleAsync(laterSignIn, app.Services, useCookies)).Should().BeFalse();
        (await roles.RoleExistsAsync(UserRoles.SystemAdmin)).Should().BeFalse();
        using var closed = await client.GetAsync(Get.Page.System.Setup);
        closed.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        closed.Headers.Location!.OriginalString.Should().Be(Get.Page.Root.Home);
    }

    private static async Task<bool> TicketHasAdminRoleAsync(HttpResponseMessage response, IServiceProvider services, bool useCookies)
    {
        if (useCookies)
        {
            var options = services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
            var cookies = SetCookieHeaderValue.ParseList(response.Headers.GetValues(HeaderNames.SetCookie).ToArray());
            // Immediate stamp validation can delete the expired setup session before issuing the login ticket.
            var application = cookies.Where(item => item.Name.Value == options.Cookie.Name).ToArray();
            var cookie = application.Should().ContainSingle(item => item.Value.Length > 0).Which;
            application[^1].Should().BeSameAs(cookie);
            return options.TicketDataFormat.Unprotect(Uri.UnescapeDataString(cookie.Value.Value!))!.Principal.IsInRole(UserRoles.SystemAdmin);
        }

        var tokens = await response.Content.ReadFromJsonAsync<AccessTokenResponse>();
        var bearer = services.GetRequiredService<IOptionsMonitor<BearerTokenOptions>>().Get(IdentityConstants.BearerScheme);
        return bearer.BearerTokenProtector.Unprotect(tokens!.AccessToken)!.Principal.IsInRole(UserRoles.SystemAdmin);
    }
}
