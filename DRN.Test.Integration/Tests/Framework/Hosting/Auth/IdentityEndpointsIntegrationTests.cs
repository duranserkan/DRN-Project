using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Hosting.Nexus;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Logging.Diagnostics;
using DRN.Nexus.Domain.NexusIdentity.Users;
using DRN.Nexus.Hosted;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Sample.Hosted.Controllers.User;
using Sample.Infra.Databases.SampleIdentity;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class IdentityEndpointsIntegrationTests
{
    [Theory]
    [DataInline]
    public async Task Rejected_Email_Change_Should_Not_Leak_Into_The_Next_Save(DrnTestContext context)
    {
        var application = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<SampleProgram>();
        var services = application.Services;
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var source = CredentialsProvider.GenerateCredentials();
        var destination = CredentialsProvider.GenerateCredentials();
        var user = await PageTestHelper.CreateConfirmedUserAsync(users, source.EmailAddress, source.Password);
        var originalStamp = user.SecurityStamp;
        var code = await users.GenerateChangeEmailTokenAsync(user, destination.EmailAddress);
        await PageTestHelper.CreateConfirmedUserAsync(users, destination.EmailAddress, destination.Password);
        var controller = ActivatorUtilities.CreateInstance<SampleIdentityRegisterController>(scope.ServiceProvider);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider } };

        var result = await controller.ApplyConfirmation(user.Id, WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(code)), destination.EmailAddress);

        result.Should().BeOfType<UnauthorizedHttpResult>();
        (await scope.ServiceProvider.GetRequiredService<SampleIdentityContext>().SaveChangesAsync()).Should().Be(0);
        using var verify = services.CreateScope();
        var persisted = (await verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>().FindByIdAsync(user.Id))!;
        persisted.UserName.Should().Be(source.EmailAddress);
        persisted.Email.Should().Be(source.EmailAddress);
        persisted.NormalizedEmail.Should().Be(users.NormalizeEmail(source.EmailAddress));
        persisted.SecurityStamp.Should().Be(originalStamp);
    }

    [Theory]
    [DataInline]
    public async Task Cookie_PostInfo_Should_Require_A_Valid_Request_Token(DrnTestContext context)
    {
        using var client = await context.ApplicationContext.CreateClientAsync<SampleProgram>();
        using var scope = context.ApplicationContext.GetCreatedApplication<SampleProgram>()!.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, credentials, key) = await PageTestHelper.CreateMfaUserAsync(users);
        var identity = Get.Endpoint.User.Identity;
        using var login = await client.PostAsJsonAsync(identity.LoginController.Login.RoutePattern + "?useCookies=true",
            new LoginRequest { Email = credentials.EmailAddress, Password = credentials.Password, TwoFactorCode = TotpUtils.GenerateTotpCode(key) });
        login.EnsureSuccessStatusCode();
        var route = identity.ManagementController.PostInfo.RoutePattern!;
        var password = CredentialsProvider.GenerateCredentials().Password;
        var change = new InfoRequest { OldPassword = credentials.Password, NewPassword = password };
        using var missing = await client.PostAsJsonAsync(route, change);
        missing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Add("RequestVerificationToken", "invalid");
        using var invalid = await client.PostAsJsonAsync(route, change);
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        client.DefaultRequestHeaders.Add("RequestVerificationToken", await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Logout));
        using var accepted = await client.PostAsJsonAsync(route, change);
        accepted.StatusCode.Should().Be(HttpStatusCode.OK);
        using var verify = context.ApplicationContext.GetCreatedApplication<SampleProgram>()!.Services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        (await persisted.CheckPasswordAsync((await persisted.FindByIdAsync(user.Id))!, password)).Should().BeTrue();
    }

    [Theory]
    [DataInline]
    public async Task Nexus_Cookie_Client_Should_Enroll_And_Manage_An_Account_Without_Razor_Pages(DrnTestContext context)
    {
        var clock = new MfaTestClock();
        using var client = await clock.CreateClientAsync<NexusProgram>(context);
        var application = context.ApplicationContext.GetCreatedApplication<NexusProgram>()!;
        var credentials = CredentialsProvider.GenerateCredentials();
        using (var scope = application.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<NexusUser>>();
            var user = new NexusUser { UserName = credentials.EmailAddress, Email = credentials.EmailAddress, EmailConfirmed = true };
            (await users.CreateAsync(user, credentials.Password)).Succeeded.Should().BeTrue();
        }

        const string tokenUrl = NexusEndpoints.Identity.GetAntiforgeryToken;
        const string loginUrl = NexusEndpoints.Identity.Login + "?useCookies=true";
        const string factorUrl = NexusEndpoints.Identity.TwoFactorAuth;
        using var anonymous = await client.GetAsync(tokenUrl);
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var setup = await client.PostAsJsonAsync(loginUrl,
            new LoginRequest { Email = credentials.EmailAddress, Password = credentials.Password });
        setup.EnsureSuccessStatusCode();
        using var missing = await client.PostAsJsonAsync(factorUrl, new TwoFactorRequest());
        missing.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        const string fetchSiteHeader = "Sec-Fetch-Site";
        var address = client.BaseAddress!;
        var origin = address.GetLeftPart(UriPartial.Authority);
        var cookies = SetCookieHeaderValue.ParseList(setup.Headers.GetValues(HeaderNames.SetCookie).ToArray());
        cookies.All(cookie => cookie.SameSite == Microsoft.Net.Http.Headers.SameSiteMode.Strict).Should().BeTrue();
        var cookieHeader = string.Join("; ", cookies.Select(cookie => $"{cookie.Name}={cookie.Value}"));
        await AssertHeaderStatusAsync(StatusCodes.Status200OK, HeaderNames.Origin, origin);
        await AssertHeaderStatusAsync(StatusCodes.Status403Forbidden, HeaderNames.Origin, $"{address.Scheme}://{address.Host}:8080");
        await AssertHeaderStatusAsync(StatusCodes.Status403Forbidden, HeaderNames.Origin, "https://other.example.test");
        await AssertHeaderStatusAsync(StatusCodes.Status403Forbidden, HeaderNames.Origin, string.Empty);
        await AssertHeaderStatusAsync(StatusCodes.Status403Forbidden, HeaderNames.Origin, origin, origin);
        await AssertHeaderStatusAsync(StatusCodes.Status200OK, fetchSiteHeader, "same-origin");
        await AssertHeaderStatusAsync(StatusCodes.Status403Forbidden, fetchSiteHeader, "same-site");
        await AssertHeaderStatusAsync(StatusCodes.Status403Forbidden, fetchSiteHeader, string.Empty);
        await AssertHeaderStatusAsync(StatusCodes.Status403Forbidden, fetchSiteHeader, "same-origin", string.Empty);

        await SetRequestTokenAsync(sendHeaders: true);
        using var provision = await client.PostAsJsonAsync(factorUrl, new TwoFactorRequest());
        provision.EnsureSuccessStatusCode();
        var initialKey = (await provision.Content.ReadFromJsonAsync<TwoFactorResponse>())!.SharedKey;
        initialKey.Should().NotBeNullOrWhiteSpace();

        using var reset = await client.PostAsJsonAsync(factorUrl, new TwoFactorRequest { ResetSharedKey = true });
        reset.EnsureSuccessStatusCode();
        reset.Headers.Contains(HeaderNames.SetCookie).Should().BeTrue();
        var key = (await reset.Content.ReadFromJsonAsync<TwoFactorResponse>())!.SharedKey;
        key.Should().NotBeNullOrWhiteSpace().And.NotBe(initialKey);
        // Only the renewed setup cookie can continue enrollment after the stamp changes.
        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        await SetRequestTokenAsync(sendHeaders: false);
        using var enable = await client.PostAsJsonAsync(factorUrl, new TwoFactorRequest
        {
            Enable = true, TwoFactorCode = clock.Next(key)
        });
        enable.EnsureSuccessStatusCode();
        (await enable.Content.ReadFromJsonAsync<TwoFactorResponse>())!.IsTwoFactorEnabled.Should().BeTrue();

        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        var loginCode = clock.Next(key);
        using var login = await client.PostAsJsonAsync(loginUrl, new LoginRequest
        {
            Email = credentials.EmailAddress, Password = credentials.Password, TwoFactorCode = loginCode
        });
        login.EnsureSuccessStatusCode();
        var completed = SetCookieHeaderValue.ParseList(login.Headers.GetValues(HeaderNames.SetCookie).ToArray());
        completed.Any(cookie => cookie.HttpOnly && !string.IsNullOrEmpty(cookie.Value.Value)).Should().BeTrue();
        completed.All(cookie => cookie.SameSite == Microsoft.Net.Http.Headers.SameSiteMode.Strict).Should().BeTrue();
        await SetRequestTokenAsync(sendHeaders: false);
        using var noProof = await client.PostAsJsonAsync(factorUrl, new TwoFactorRequest { ResetRecoveryCodes = true });
        await ProblemDetailsAssertions.AssertValidationErrorAsync(noProof, "RequiresTwoFactor");
        using var replay = await client.PostAsJsonAsync(factorUrl, new TwoFactorRequest { ResetRecoveryCodes = true, TwoFactorCode = loginCode });
        await ProblemDetailsAssertions.AssertValidationErrorAsync(replay, "InvalidTwoFactorCode");
        using var replace = await client.PostAsJsonAsync(factorUrl, new TwoFactorRequest { ResetRecoveryCodes = true, TwoFactorCode = clock.Next(key) });
        replace.EnsureSuccessStatusCode();
        (await replace.Content.ReadFromJsonAsync<TwoFactorResponse>())!.RecoveryCodes.Should().HaveCount(10);
        using var info = await client.PostAsJsonAsync(NexusEndpoints.Identity.PostInfo, new InfoRequest());
        info.EnsureSuccessStatusCode();
        (await info.Content.ReadFromJsonAsync<InfoResponse>())!.Email.Should().Be(credentials.EmailAddress);

        async Task AssertHeaderStatusAsync(int expectedStatus, string header, params string[] values)
        {
            // Set the header directly because TestHost's HttpClient adapter drops a single empty value.
            var response = await application.Server.SendAsync(http =>
            {
                http.Request.Method = HttpMethods.Get;
                http.Request.Scheme = address.Scheme;
                // Match TestHost's client by omitting the default port from Host.
                http.Request.Host = HostString.FromUriComponent(address.Authority);
                http.Request.Path = "/" + tokenUrl;
                http.Request.Headers.Cookie = cookieHeader;
                http.Request.Headers[header] = values;
            });
            await using var body = response.Response.Body;
            response.Response.StatusCode.Should().Be(expectedStatus);
        }

        async Task SetRequestTokenAsync(bool sendHeaders)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, tokenUrl);
            if (sendHeaders)
            {
                request.Headers.Add(fetchSiteHeader, "same-origin");
                request.Headers.Add(HeaderNames.Origin, origin);
            }
            using var response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            response.Headers.CacheControl!.NoStore.Should().BeTrue();
            var tokens = (await response.Content.ReadFromJsonAsync<AntiforgeryTokenResponse>())!;
            tokens.HeaderName.Should().Be("RequestVerificationToken");
            tokens.RequestToken.Should().NotBeNullOrWhiteSpace();
            client.DefaultRequestHeaders.Add(tokens.HeaderName, tokens.RequestToken);
        }
    }

    [Theory]
    [DataInline]
    public async Task Concurrent_Email_Changes_Should_Commit_Both_Identifiers_For_Only_One_Account(DrnTestContext context)
    {
        var destination = CredentialsProvider.GenerateCredentials().EmailAddress;
        var bothValidated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrivals = 0;
        async Task BeforeSaveAsync(SampleUser user, CancellationToken cancellationToken)
        {
            if (user.Email != destination) return;
            if (Interlocked.Increment(ref arrivals) == 2) bothValidated.TrySetResult();
            await bothValidated.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }

        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
            services.Replace(ServiceDescriptor.Scoped<IUserStore<SampleUser>>(provider => new ConcurrentEmailStore(
                provider.GetRequiredService<SampleIdentityContext>(), provider.GetRequiredService<IIdentityMfaSecretProtector>(), BeforeSaveAsync)))));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient();
        using var seed = application.Services.CreateScope();
        var users = seed.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var route = Get.Endpoint.User.Identity.RegisterController.ConfirmEmail.RoutePattern!;
        async Task<(SampleUser Account, string Link)> CreateLinkAsync()
        {
            var email = CredentialsProvider.GenerateCredentials().EmailAddress;
            var user = new SampleUser { Email = email, UserName = email, EmailConfirmed = true };
            (await users.CreateAsync(user)).Succeeded.Should().BeTrue();
            var token = await users.GenerateChangeEmailTokenAsync(user, destination);
            var code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
            return (user, $"{route}?userId={user.Id}&code={code}&changedEmail={Uri.EscapeDataString(destination)}");
        }

        var first = await CreateLinkAsync();
        var second = await CreateLinkAsync();
        using var peer = application.CreateClient();
        var responses = await Task.WhenAll(PageTestHelper.ConfirmEmailAsync(client, first.Link), PageTestHelper.ConfirmEmailAsync(peer, second.Link));
        using var firstResponse = responses[0];
        using var secondResponse = responses[1];
        arrivals.Should().Be(2);
        responses.Select(response => response.StatusCode).Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Unauthorized]);
        using var verify = application.Services.CreateScope();
        var persisted = verify.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        foreach (var (account, response) in new[] { (first.Account, firstResponse), (second.Account, secondResponse) })
        {
            var current = (await persisted.FindByIdAsync(account.Id))!;
            current.Email.Should().Be(response.IsSuccessStatusCode ? destination : account.Email);
            current.UserName.Should().Be(current.Email);
            current.EmailConfirmed.Should().BeTrue();
        }
    }

    private sealed class ConcurrentEmailStore(SampleIdentityContext context, IIdentityMfaSecretProtector protector,
        Func<SampleUser, CancellationToken, Task> beforeSave)
        : DrnProtectedUserStore<SampleUser, IdentityRole, SampleIdentityContext, string>(context, protector)
    {
        public override async Task<IdentityResult> UpdateAsync(SampleUser user, CancellationToken cancellationToken = default)
        {
            // ChangeEmailAsync has validated both identifiers. Hold the first writer until the second reaches the store.
            await beforeSave(user, cancellationToken);
            return await base.UpdateAsync(user, cancellationToken);
        }
    }

    [Theory]
    [DataInline]
    public async Task Enrolled_Account_Without_A_Usable_Factor_Should_Not_Receive_A_Password_Only_Session(DrnTestContext context)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
            services.PostConfigure<IdentityOptions>(options => options.Tokens.ProviderMap.Remove(TokenOptions.DefaultEmailProvider))));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var credentials = CredentialsProvider.GenerateCredentials();
        var user = new SampleUser { UserName = credentials.EmailAddress, Email = credentials.EmailAddress, EmailConfirmed = true };
        (await users.CreateAsync(user, credentials.Password)).Succeeded.Should().BeTrue();
        (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();
        (await users.GetValidTwoFactorProvidersAsync(user)).Should().BeEmpty();

        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Login);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.Email"] = credentials.EmailAddress,
            ["Input.Password"] = credentials.Password,
            ["__RequestVerificationToken"] = token
        });
        var cancellationToken = TestContext.Current.CancellationToken;
        using var browserLogin = await client.PostAsync(Get.Page.User.Login, form, cancellationToken);
        browserLogin.StatusCode.Should().Be(HttpStatusCode.OK);
        (await browserLogin.Content.ReadAsStringAsync(cancellationToken)).Should().Contain("Invalid login attempt.");
        using var info = await client.GetAsync(Get.Endpoint.User.Identity.ManagementController.GetInfo.RoutePattern!, cancellationToken);
        info.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var apiLogin = await client.PostAsJsonAsync(Get.Endpoint.User.Identity.LoginController.Login.RoutePattern!,
            new LoginRequest { Email = credentials.EmailAddress, Password = credentials.Password }, cancellationToken);
        apiLogin.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [DataInline(true)]
    [DataInline(false)]
    public async Task Cookie_Login_Should_Honor_Remembered_Clients_Only_Without_Global_Mfa(
        DrnTestContext context, bool enforceMfa)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services =>
            {
                if (!enforceMfa)
                    services.PostConfigure<AuthorizationOptions>(options =>
                        options.DefaultPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
            }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var (user, credentials, authenticatorKey) = await PageTestHelper.CreateMfaUserAsync(manager);
        using (var issuanceScope = application.Services.CreateScope())
        {
            var signIn = issuanceScope.ServiceProvider.GetRequiredService<SignInManager<SampleUser>>();
            signIn.Context = new DefaultHttpContext { RequestServices = issuanceScope.ServiceProvider };
            var pipeline = new ApplicationBuilder(issuanceScope.ServiceProvider);
            pipeline.UseCookiePolicy();
            pipeline.Run(_ => signIn.RememberTwoFactorClientAsync(user));
            await pipeline.Build()(signIn.Context);
            signIn.Context.Response.Headers.ContainsKey("Set-Cookie").Should().Be(!enforceMfa);
            if (!enforceMfa)
            {
                var remember = SetCookieHeaderValue.Parse(signIn.Context.Response.Headers.SetCookie.Single()!);
                remember.SameSite.Should().Be(Microsoft.Net.Http.Headers.SameSiteMode.Strict);
                remember.HttpOnly.Should().BeTrue();
            }
        }
        await PageTestHelper.AddRememberedClientCookieAsync(client, scope.ServiceProvider, user);
        var loginUrl = $"{Get.Endpoint.User.Identity.LoginController.Login.RoutePattern!}?useCookies=true";

        using var rememberedLogin = await client.PostAsJsonAsync(loginUrl, new LoginRequest
        {
            Email = credentials.EmailAddress,
            Password = credentials.Password
        });
        if (!enforceMfa)
        {
            rememberedLogin.StatusCode.Should().Be(HttpStatusCode.OK);
            return;
        }

        rememberedLogin.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var mfaLogin = await client.PostAsJsonAsync(loginUrl, new LoginRequest
        {
            Email = credentials.EmailAddress,
            Password = credentials.Password,
            TwoFactorCode = TotpUtils.GenerateTotpCode(authenticatorKey)
        });
        mfaLogin.StatusCode.Should().Be(HttpStatusCode.OK);
        if (mfaLogin.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            var options = application.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>();
            var remembered = options.Get(IdentityConstants.TwoFactorRememberMeScheme).Cookie.Name;
            SetCookieHeaderValue.ParseList(setCookies.ToArray()).Any(cookie =>
                (cookie.Name.Value == remembered || cookie.Name.Value == $"__Host-{remembered}") &&
                !string.IsNullOrEmpty(cookie.Value.Value)).Should().BeFalse();
        }

        using var secondLoginWithoutCode = await client.PostAsJsonAsync(loginUrl, new LoginRequest
        {
            Email = credentials.EmailAddress,
            Password = credentials.Password
        });
        secondLoginWithoutCode.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
