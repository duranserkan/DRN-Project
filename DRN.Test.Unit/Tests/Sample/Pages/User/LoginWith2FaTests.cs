using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sample.Hosted.Pages.User;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using IdentitySignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace DRN.Test.Unit.Tests.Sample.Pages.User;

public class LoginWith2FaTests
{
    [Fact]
    public async Task Missing_Mfa_State_Should_Use_Page_Routing_For_Both_Handlers()
    {
        var context = new DefaultHttpContext();
        context.Request.PathBase = "/api";
        var model = new LoginWith2Fa(null!) { PageContext = new PageContext { HttpContext = context } };

        model.OnGet(false).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/User/Login");
        (await model.OnPostAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/User/Login");
    }

    [Theory]
    [DataInlineUnit(null, 1)]
    [DataInlineUnit("0", 1)]
    [DataInlineUnit("1", 2)]
    [DataInlineUnit("not-a-number", 1)]
    [DataInlineUnit("-1", 1)]
    [DataInlineUnit("2147483647", 1)]
    public void TrackInvalidCodeAttempt_Should_Write_Incremented_Or_Reset_Attempt_Cookie(string? cookieValue, int expectedAttempts)
    {
        var model = new LoginWith2Fa(null!);
        var context = CreateContext(cookieValue);

        var attempts = model.TrackInvalidCodeAttempt(context);

        attempts.Should().Be(expectedAttempts);
        var setCookie = context.Response.Headers.SetCookie.ToString();
        setCookie.Should().Contain($"InvalidCodeAttempts={expectedAttempts}");
        setCookie.Should().Contain("httponly");
        setCookie.Should().Contain("samesite=strict");
        setCookie.Should().Contain("max-age=300");
    }

    [Fact]
    public void Attempt_Cookie_Append_And_Delete_Should_Be_Essential_And_Bounded()
    {
        var cookies = Substitute.For<IResponseCookies>();
        CookieOptions? appendedOptions = null;
        CookieOptions? deletedOptions = null;
        cookies.When(c => c.Append("InvalidCodeAttempts", "1", Arg.Any<CookieOptions>()))
            .Do(call => appendedOptions = call.Arg<CookieOptions>());
        cookies.When(c => c.Delete("InvalidCodeAttempts", Arg.Any<CookieOptions>()))
            .Do(call => deletedOptions = call.Arg<CookieOptions>());

        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        var feature = Substitute.For<IResponseCookiesFeature>();
        feature.Cookies.Returns(cookies);
        context.Features.Set(feature);

        var model = new LoginWith2Fa(null!);
        model.TrackInvalidCodeAttempt(context).Should().Be(1);
        LoginWith2Fa.ResetInvalidCodeAttempts(context);

        appendedOptions.Should().NotBeNull();
        appendedOptions!.IsEssential.Should().BeTrue();
        appendedOptions.HttpOnly.Should().BeTrue();
        appendedOptions.SameSite.Should().Be(SameSiteMode.Strict);
        appendedOptions.Secure.Should().BeTrue();
        appendedOptions.MaxAge.Should().Be(TimeSpan.FromMinutes(5));

        deletedOptions.Should().NotBeNull();
        deletedOptions!.IsEssential.Should().BeTrue();
        deletedOptions.HttpOnly.Should().BeTrue();
        deletedOptions.SameSite.Should().Be(SameSiteMode.Strict);
        deletedOptions.Secure.Should().BeTrue();
    }

    [Fact]
    public async Task OnPostAsync_When_Pending_TwoFactor_Session_Expired_Should_SignOut_Clear_Cookie_And_Redirect_To_Login()
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        signInManager.GetTwoFactorAuthenticationUserAsync().Returns((SampleUser?)null);
        var context = CreateMfaInProgressContext("user-1");
        var model = new LoginWith2Fa(signInManager) { PageContext = new PageContext { HttpContext = context } };

        var result = await model.OnPostAsync();

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/User/Login");
        await signInManager.Received(1).SignOutAsync();
        context.Response.Headers.SetCookie.ToString().Should().Contain("InvalidCodeAttempts=;");
    }

    [Fact]
    public async Task OnPostAsync_When_Pending_User_Mismatches_Principal_Should_Return_Forbid_Without_SigningOut()
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var otherUser = new SampleUser { Id = "user-2" };
        signInManager.GetTwoFactorAuthenticationUserAsync().Returns(otherUser);
        userManager.GetUserId(Arg.Any<ClaimsPrincipal>()).Returns("user-1");
        userManager.GetUserIdAsync(otherUser).Returns("user-2");

        var model = new LoginWith2Fa(signInManager)
        {
            PageContext = new PageContext { HttpContext = CreateMfaInProgressContext("user-1") }
        };

        var result = await model.OnPostAsync();

        var forbid = result.Should().BeOfType<ForbidResult>().Which;
        forbid.AuthenticationSchemes.Should().Contain(IdentityConstants.ApplicationScheme);
        await signInManager.DidNotReceive().SignOutAsync();
    }

    [Fact]
    public async Task OnPostAsync_When_LockedOut_Should_Clear_Cookie_SignOut_And_Redirect_To_Lockout()
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var user = new SampleUser { Id = "user-1" };
        signInManager.GetTwoFactorAuthenticationUserAsync().Returns(user);
        userManager.GetUserId(Arg.Any<ClaimsPrincipal>()).Returns("user-1");
        userManager.GetUserIdAsync(user).Returns("user-1");
        signInManager.TwoFactorAuthenticatorSignInAsync("123456", false, false).Returns(IdentitySignInResult.LockedOut);

        var context = CreateMfaInProgressContext("user-1");
        var model = new LoginWith2Fa(signInManager)
        {
            Login2FaModel = new Login2FaModel { TwoFactorCode = "123456" },
            PageContext = new PageContext { HttpContext = context }
        };

        var result = await model.OnPostAsync();

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/User/Lockout");
        await signInManager.Received(1).SignOutAsync();
        context.Response.Headers.SetCookie.ToString().Should().Contain("InvalidCodeAttempts=;");
    }

    [Theory]
    [DataInlineUnit("~/orders?view=open", "~/orders?view=open")]
    [DataInlineUnit("//example.test", "")]
    [DataInlineUnit("/\\example.test", "")]
    public void OnGet_Should_Keep_Only_Local_Return_Urls(string returnUrl, string expected)
    {
        using var users = CreateUserManager();
        var page = new LoginWith2Fa(CreateSignInManager(users))
        {
            PageContext = new PageContext
            {
                HttpContext = CreateMfaInProgressContext("user-1"),
                ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
            },
            Url = CreateUrlHelper()
        };

        page.OnGet(false, returnUrl).Should().BeOfType<PageResult>();
        page.Login2FaModel.ReturnUrl.Should().Be(expected);
    }

    [Theory]
    [DataInlineUnit("123 456", "/User/Profile/Details", null, "/User/Profile/Details")]
    [DataInlineUnit("123-456", "", "/User/Profile/Details", "/User/Profile/Details")]
    [DataInlineUnit("123456", "https://evil.example", null, null)]
    [DataInlineUnit("123456", "~/orders?view=open", null, "~/orders?view=open")]
    [DataInlineUnit("123456", "//example.test", null, null)]
    [DataInlineUnit("123456", "/\\example.test", null, null)]
    public async Task OnPostAsync_Should_Strip_Spaces_And_Hyphens_And_Validate_ReturnUrl(
        string submittedCode, string? formReturnUrl, string? queryReturnUrl, string? expectedLocalRedirect)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var user = new SampleUser { Id = "user-1" };
        signInManager.GetTwoFactorAuthenticationUserAsync().Returns(user);
        userManager.GetUserId(Arg.Any<ClaimsPrincipal>()).Returns("user-1");
        userManager.GetUserIdAsync(user).Returns("user-1");
        signInManager.TwoFactorAuthenticatorSignInAsync("123456", true, false).Returns(IdentitySignInResult.Success);

        var model = new LoginWith2Fa(signInManager)
        {
            Login2FaModel = new Login2FaModel { TwoFactorCode = submittedCode, RememberMe = true, ReturnUrl = formReturnUrl },
            PageContext = new PageContext { HttpContext = CreateMfaInProgressContext("user-1") },
            Url = CreateUrlHelper()
        };

        var result = await model.OnPostAsync(queryReturnUrl);

        await signInManager.Received(1).TwoFactorAuthenticatorSignInAsync("123456", true, false);
        if (expectedLocalRedirect != null)
            result.Should().BeOfType<LocalRedirectResult>().Which.Url.Should().Be(expectedLocalRedirect);
        else
            result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Home");
    }

    private static DefaultHttpContext CreateContext(string? cookieValue)
    {
        var context = new DefaultHttpContext();
        if (cookieValue != null)
            context.Request.Headers.Cookie = $"InvalidCodeAttempts={Uri.EscapeDataString(cookieValue)}";

        return context;
    }

    private static DefaultHttpContext CreateMfaInProgressContext(string userId) => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId),
            new Claim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaInProgress)
        ], IdentityConstants.ApplicationScheme))
    };

    private static UrlHelper CreateUrlHelper() => new(new ActionContext { RouteData = new() });

    private static UserManager<SampleUser> CreateUserManager() => Substitute.For<UserManager<SampleUser>>(
        Substitute.For<IUserStore<SampleUser>>(), Options.Create(new IdentityOptions()), new PasswordHasher<SampleUser>(),
        Array.Empty<IUserValidator<SampleUser>>(), Array.Empty<IPasswordValidator<SampleUser>>(),
        new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(), Substitute.For<IServiceProvider>(),
        NullLogger<UserManager<SampleUser>>.Instance);

    private static SignInManager<SampleUser> CreateSignInManager(UserManager<SampleUser> users) => Substitute.For<SignInManager<SampleUser>>(
        users, Substitute.For<IHttpContextAccessor>(), Substitute.For<IUserClaimsPrincipalFactory<SampleUser>>(),
        Options.Create(new IdentityOptions()), NullLogger<SignInManager<SampleUser>>.Instance,
        Substitute.For<IAuthenticationSchemeProvider>(), Substitute.For<IUserConfirmation<SampleUser>>());
}
