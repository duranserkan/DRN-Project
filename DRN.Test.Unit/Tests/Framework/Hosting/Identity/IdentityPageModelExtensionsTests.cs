using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Scope;
using DRN.Test.Utils.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using IdentitySignInResult = Microsoft.AspNetCore.Identity.SignInResult;
using static DRN.Test.Unit.Tests.Framework.Hosting.Identity.IdentityUnitTestSupport;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public class IdentityPageModelExtensionsTests
{
    [Fact]
    public void CreatePartialMfaCookieProperties_Should_Create_FiveMinute_NonRefreshable_NonPersistent_Properties()
    {
        var now = new DateTimeOffset(2026, 12, 14, 18, 0, 0, TimeSpan.Zero);
        var properties = IdentityMfaPolicy.CreatePartialMfaCookieProperties(new TestTimeProvider(now));

        IdentityMfaPolicy.PartialMfaLifetime.Should().Be(TimeSpan.FromMinutes(5));
        properties.AllowRefresh.Should().BeFalse();
        properties.IsPersistent.Should().BeFalse();
        properties.ExpiresUtc.Should().Be(now.AddMinutes(5));
    }

    [Fact]
    public async Task SignInForMfaSetup_And_Challenge_Should_Issue_Restricted_Cookies()
    {
        var now = new DateTimeOffset(2026, 12, 14, 18, 5, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(now);
        using var users = CreateUserManager();
        var signIn = CreateSignInManager(users);
        var user = new SampleUser { Id = "u1" };

        AuthenticationProperties? setupProps = null;
        AuthenticationProperties? challengeProps = null;
        signIn.SignInAsync(user, Arg.Do<AuthenticationProperties>(p => setupProps = p), MfaClaimValues.MfaSetupRequired)
            .Returns(Task.CompletedTask);
        signIn.SignInAsync(user, Arg.Do<AuthenticationProperties>(p => challengeProps = p), MfaClaimValues.MfaInProgress)
            .Returns(Task.CompletedTask);

        await signIn.SignInForMfaSetupAsync(user, clock);
        await signIn.SignInForMfaChallengeAsync(user, clock);

        setupProps.Should().NotBeNull();
        setupProps!.AllowRefresh.Should().BeFalse();
        setupProps.IsPersistent.Should().BeFalse();
        setupProps.ExpiresUtc.Should().Be(now.AddMinutes(5));

        challengeProps.Should().NotBeNull();
        challengeProps!.AllowRefresh.Should().BeFalse();
        challengeProps.IsPersistent.Should().BeFalse();
        challengeProps.ExpiresUtc.Should().Be(now.AddMinutes(5));
    }

    [Fact]
    public async Task Restricted_Helpers_Should_Reject_Bearer_And_Forwarded_SignIn_Before_Writing()
    {
        using var users = CreateUserManager();
        var manager = CreateSignInManager(users);
        var services = new ServiceCollection().AddLogging();
        services.AddAuthentication().AddCookie(IdentityConstants.ApplicationScheme, options =>
            options.ForwardSignIn = IdentityConstants.BearerScheme);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        await using var provider = services.BuildServiceProvider();
        manager.Context = new DefaultHttpContext { RequestServices = provider };
        var user = new SampleUser();

        foreach (var scheme in new[] { IdentityConstants.BearerScheme, IdentityConstants.ApplicationScheme })
        {
            manager.AuthenticationScheme = scheme;
            Func<Task> setup = () => manager.SignInForMfaSetupAsync(user, TimeProvider.System);
            Func<Task> challenge = () => manager.SignInForMfaChallengeAsync(user, TimeProvider.System);
            await setup.Should().ThrowAsync<ConfigurationException>().WithMessage("*Identity.Application*");
            await challenge.Should().ThrowAsync<ConfigurationException>().WithMessage("*Identity.Application*");
        }
        await manager.DidNotReceiveWithAnyArgs().SignInAsync(default!, default(AuthenticationProperties)!, default);
        manager.Context.Response.HasStarted.Should().BeFalse();
    }

    [Fact]
    public void AddIdentityErrors_And_PageWithIdentityErrors_Should_Support_Default_And_FieldSelector()
    {
        var page = new ProbePageModel { PageContext = new PageContext { HttpContext = new DefaultHttpContext() } };
        var result = IdentityResult.Failed(
            new IdentityError { Code = "PasswordTooShort", Description = "Too short." },
            new IdentityError { Code = "Other", Description = "General error." });

        page.PageWithIdentityErrors(result, static error => error.Code == "PasswordTooShort" ? "Input.Password" : string.Empty)
            .Should().BeOfType<PageResult>();

        page.ModelState["Input.Password"]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be("Too short.");
        page.ModelState[string.Empty]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be("General error.");
    }

    [Theory]
    [DataInlineUnit("explicit-page", "/Explicit/Setup", null, null, "/Explicit/Setup")]
    [DataInlineUnit("discovered-page", null, "/Discovered/Setup", null, "/Discovered/Setup")]
    [DataInlineUnit("explicit-url", null, "/Discovered/Setup", "~/custom-setup?step=1", "/gateway/custom-setup?step=1")]
    public async Task RedirectToMfaSetupAsync_Should_Resolve_Explicit_Discovered_And_Configured_Destinations(
        string scenario, string? pageName, string? discoveredSetup, string? explicitUrl, string expected)
    {
        using var users = CreateUserManager();
        var signIn = CreateSignInManager(users);
        var user = new SampleUser { Id = "u1" };
        var pageOptions = new DrnPageOptions();
        pageOptions.MfaRedirection.DiscoveredRoutes = new MfaPageRoutes { SetupPageName = discoveredSetup };
        if (explicitUrl != null)
            pageOptions.MfaRedirection.MfaSetupUrl = explicitUrl;
        using var services = new ServiceCollection().AddSingleton(Options.Create(pageOptions)).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services, Request = { PathBase = "/gateway" } };
        var page = new ProbePageModel { PageContext = new PageContext { HttpContext = http } };

        var result = await page.RedirectToMfaSetupAsync(signIn, user, TimeProvider.System, pageName);

        await signIn.Received(1).SignInAsync(user, Arg.Is<AuthenticationProperties>(p =>
            p.AllowRefresh == false && p.IsPersistent == false && p.ExpiresUtc.HasValue), MfaClaimValues.MfaSetupRequired);
        if (scenario == "explicit-url")
            result.Should().BeOfType<LocalRedirectResult>().Which.Url.Should().Be(expected);
        else
            result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(expected);
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("https://evil.example/setup")]
    [DataInlineUnit("//evil.example/setup")]
    [DataInlineUnit("/setup\r\nX-Injected: 1")]
    public async Task RedirectToMfaSetupAsync_Should_Reject_Missing_Or_NonLocal_Configured_Url(DrnTestContextUnit context, string? explicitUrl)
    {
        ScopeContext.InitializeForTest(context);
        using var users = CreateUserManager();
        var signIn = CreateSignInManager(users);
        var user = new SampleUser { Id = "u1" };
        var pageOptions = new DrnPageOptions();
        if (explicitUrl != null)
        {
            pageOptions.MfaRedirection.MfaSetupUrl = explicitUrl;
            pageOptions.MfaRedirection.MfaLoginUrl = explicitUrl;
        }
        using var services = new ServiceCollection().AddSingleton(Options.Create(pageOptions)).BuildServiceProvider();
        var page = new ProbePageModel { PageContext = new PageContext { HttpContext = new DefaultHttpContext { RequestServices = services } } };

        Func<Task> setup = () => page.RedirectToMfaSetupAsync(signIn, user, TimeProvider.System);
        Func<Task> challenge = () => page.RedirectToMfaChallengeAsync(signIn, user, TimeProvider.System);

        await setup.Should().ThrowAsync<ConfigurationException>().WithMessage("*MfaRedirection.MfaSetupUrl*");
        await challenge.Should().ThrowAsync<ConfigurationException>().WithMessage("*MfaRedirection.MfaLoginUrl*");
        ScopeContext.Problem.Detail.Should().BeNull();
        await signIn.DidNotReceiveWithAnyArgs().SignInAsync(default!, default(AuthenticationProperties)!, default);
    }

    [Theory]
    [DataInlineUnit("/Explicit/Verify", "/Orders", true, "/Orders")]
    [DataInlineUnit(null, null, false, "")]
    [DataInlineUnit(null, "~/Orders", true, "~/Orders")]
    [DataInlineUnit(null, "//external.example/", false, "")]
    public async Task Challenge_Page_Should_Receive_Local_ReturnUrl_And_Boolean_RememberMe(
        string? pageName, string? returnUrl, bool rememberMe, string expectedReturnUrl)
    {
        using var users = CreateUserManager();
        var options = new DrnPageOptions();
        options.MfaRedirection.DiscoveredRoutes = new MfaPageRoutes { ChallengePageName = "/Discovered/Verify" };
        using var services = new ServiceCollection().AddSingleton(Options.Create(options)).BuildServiceProvider();
        var page = new ProbePageModel
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await page.RedirectToMfaChallengeAsync(CreateSignInManager(users), new SampleUser { Id = "u1" },
            TimeProvider.System, pageName, returnUrl, rememberMe);

        var redirect = result.Should().BeOfType<RedirectToPageResult>().Which;
        redirect.PageName.Should().Be(pageName ?? "/Discovered/Verify");
        redirect.RouteValues!["ReturnUrl"].Should().Be(expectedReturnUrl);
        redirect.RouteValues!["RememberMe"].Should().Be(rememberMe);
    }

    [Theory]
    [DataInlineUnit("/Orders", true, "/Orders")]
    [DataInlineUnit("https://evil.example/", false, "")]
    [DataInlineUnit("//evil.example/", true, "")]
    public async Task RedirectToMfaChallengeAsync_Should_Sanitize_ReturnUrl_And_Preserve_Explicit_Url_Fragment(
        string submittedReturnUrl, bool rememberMe, string expectedReturnUrl)
    {
        using var users = CreateUserManager();
        var signIn = CreateSignInManager(users);
        var user = new SampleUser { Id = "u1" };
        var pageOptions = new DrnPageOptions();
        pageOptions.MfaRedirection.MfaLoginUrl = "~/verify?step=2&returnURL=old&REMEMBERme=false&%52eturnUrl=old&step=x%20y#code";
        using var services = new ServiceCollection().AddSingleton(Options.Create(pageOptions)).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services, Request = { PathBase = "/gateway" } };
        var page = new ProbePageModel { PageContext = new PageContext { HttpContext = http } };

        var result = await page.RedirectToMfaChallengeAsync(signIn, user, TimeProvider.System,
            returnUrl: submittedReturnUrl, rememberMe: rememberMe);

        var redirect = result.Should().BeOfType<LocalRedirectResult>().Which.Url;
        redirect.Should().Be($"/gateway/verify?step=2&step=x%20y&ReturnUrl={Uri.EscapeDataString(expectedReturnUrl)}&RememberMe={rememberMe}#code");
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Login_Page_Should_Hide_An_Unavailable_Password_Check(bool enrolled)
    {
        using var users = CreateUserManager();
        var signIn = CreateSignInManager(users);
        var user = new SampleUser { Id = "u1" };
        users.FindByEmailAsync("u@example.test").Returns(user);
        signIn.CanSignInAsync(user).Returns(true);
        users.GetTwoFactorEnabledAsync(user).Returns(enrolled);
        signIn.CheckPasswordSignInAsync(user, "Password!1", true).Returns(UnavailableSignInResult.Instance);
        signIn.PasswordSignInAsync(user, "Password!1", false, true).Returns(UnavailableSignInResult.Instance);
        var auth = Options.Create(new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
        });
        var page = new MinimalLoginPage(signIn, auth, TimeProvider.System, AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = "u@example.test", Password = "Password!1" },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        (await page.OnPostAsync()).Should().BeOfType<PageResult>();
        page.ModelState[string.Empty]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be("Invalid login attempt.");
    }

    [Theory]
    [DataInlineUnit]
    public async Task Minimal_Mfa_And_Login_Subclasses_Should_Resolve_Discovered_Page_Names_And_Inherit_Attributes(DrnTestContextUnit context)
    {
        typeof(MinimalLoginPage).GetCustomAttribute<AllowAnonymousAttribute>(inherit: true).Should().NotBeNull();
        typeof(MinimalLoginPage).GetCustomAttribute<IdentityLoginPageAttribute>(inherit: true).Should().NotBeNull();
        typeof(MinimalLoginPage).GetCustomAttribute<IdentityRequestAttribute>(inherit: true).Should().NotBeNull();
        typeof(MinimalLoginPage).GetCustomAttribute<ResponseCacheAttribute>(inherit: true)!.NoStore.Should().BeTrue();

        using var users = CreateUserManager();
        var signIn = CreateSignInManager(users);
        var user = new SampleUser { Id = "u1", Email = "u@example.test" };
        users.FindByEmailAsync("u@example.test").Returns(user);
        signIn.CanSignInAsync(user).Returns(true);
        users.GetTwoFactorEnabledAsync(user).Returns(false);
        signIn.CheckPasswordSignInAsync(user, "Password!1", true).Returns(IdentitySignInResult.Success);

        var pageOptions = new DrnPageOptions();
        pageOptions.MfaRedirection.DiscoveredRoutes = new MfaPageRoutes
        {
            LoginPageName = "/Account/Login",
            LogoutPageName = "/Account/Logout",
            SetupPageName = "/Account/SetupMfa",
            ChallengePageName = "/Account/VerifyMfa"
        };
        using var services = new ServiceCollection().AddSingleton(Options.Create(pageOptions)).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };

        var authOptions = Options.Create(new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
        });
        var login = new MinimalLoginPage(signIn, authOptions, TimeProvider.System, AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = "u@example.test", Password = "Password!1" },
            PageContext = new PageContext { HttpContext = http }
        };
        (await login.OnPostAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Account/SetupMfa");

        var challenge = new MinimalLoginWith2FaPage(signIn) { PageContext = new PageContext { HttpContext = http } };
        challenge.OnGet(false).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Account/Login");

        var enrollment = new MinimalEnableAuthenticatorPage(signIn, authOptions, AuthenticationClaimConfig.Default)
        {
            PageContext = new PageContext { HttpContext = http }
        };
        (await enrollment.OnGetAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Account/Logout");

        ScopeContext.InitializeForTest(context);
        var unresolvedChallenge = new MinimalLoginWith2FaPage(signIn)
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };
        Action unresolved = () => _ = unresolvedChallenge.OnGet(false);
        unresolved.Should().Throw<ConfigurationException>().WithMessage("*LoginPageName*");
    }

    private sealed class ProbePageModel : PageModel;

    private sealed class MinimalLoginPage(
        SignInManager<SampleUser> signInManager,
        IOptions<AuthorizationOptions> authorizationOptions,
        TimeProvider timeProvider,
        AuthenticationClaimConfig claimConfig)
        : LoginPageModel<SampleUser>(signInManager, authorizationOptions, timeProvider, claimConfig)
    {
        protected override string HomePageName => "/Home";
    }

    private sealed class MinimalLoginWith2FaPage(SignInManager<SampleUser> signInManager)
        : LoginWith2FaPageModel<SampleUser>(signInManager)
    {
        protected override string LockoutPageName => "/Lockout";
        protected override string HomePageName => "/Home";
    }

    private sealed class MinimalEnableAuthenticatorPage(
        SignInManager<SampleUser> signInManager,
        IOptions<AuthorizationOptions> authorization,
        AuthenticationClaimConfig claims)
        : EnableAuthenticatorPageModel<SampleUser>(signInManager, authorization, claims);
}
