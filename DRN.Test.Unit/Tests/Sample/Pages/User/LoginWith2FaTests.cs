using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using static DRN.Test.Unit.Tests.Framework.Hosting.Identity.IdentityUnitTestSupport;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging;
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
        var context = CreateContext(cookieValue);

        var attempts = LoginWith2Fa.TrackInvalidCodeAttempt(context);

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

        LoginWith2Fa.TrackInvalidCodeAttempt(context).Should().Be(1);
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
        var logger = Substitute.For<ILogger>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);
        signInManager.Logger = logger;
        signInManager.GetTwoFactorAuthenticationUserAsync().Returns((SampleUser?)null);
        userManager.GetUserId(Arg.Is<ClaimsPrincipal>(principal => principal.Identity != null && principal.Identity.IsAuthenticated)).Returns("user-1");
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var context = CreateMfaInProgressContext("user-1");
        signInManager.When(x => x.SignOutAsync()).Do(_ => context.User = new ClaimsPrincipal(new ClaimsIdentity()));
        context.Features.Set<IScopedLog>(log);
        var model = new LoginWith2Fa(signInManager) { PageContext = new PageContext { HttpContext = context } };

        var result = await model.OnPostAsync();

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/User/Login");
        await signInManager.Received(1).SignOutAsync();
        userManager.Received(1).GetUserId(Arg.Is<ClaimsPrincipal>(principal => principal.Identity != null && principal.Identity.IsAuthenticated));
        context.Response.Headers.SetCookie.ToString().Should().Contain("InvalidCodeAttempts=;");
        log.HasWarning.Should().BeFalse();
        log.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
        log.EventOutcome.Should().Be("failed");
        log.EventReason.Should().Be("missing_two_factor_session");
        var logs = log.GetLogs();
        logs["IdentitySignInFailureStage"].Should().Be("TwoFactor");
        logs["IdentityAuditUserId"].Should().Be("user-1");
        ((List<object>)logs["AdditionalEvents"]).Should().Equal(
            new ScopeEvent(HostingLogEvents.IdentityRevocation, "forced", "expired_two_factor_sign_out"));
        var signInFailedCall = logger.ReceivedCalls().Should().ContainSingle(call =>
            call.GetMethodInfo().Name == nameof(ILogger.Log) &&
            Equals(call.GetArguments()[0], LogLevel.Warning) &&
            Equals(call.GetArguments()[1], HostingLogEvents.IdentitySignInFailed)).Which;
        signInFailedCall.GetArguments()[2]!.ToString().Should().Contain("for user user-1 at stage TwoFactor");
        logger.ReceivedCalls().Should().ContainSingle(call =>
            call.GetMethodInfo().Name == nameof(ILogger.Log) &&
            Equals(call.GetArguments()[0], LogLevel.Warning) &&
            Equals(call.GetArguments()[1], HostingLogEvents.IdentityRevocation));
    }

    [Fact]
    public async Task OnPostAsync_When_Pending_User_Mismatches_Principal_Should_Return_Forbid_Without_SigningOut()
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var logger = Substitute.For<ILogger>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);
        signInManager.Logger = logger;
        var otherUser = new SampleUser { Id = "user-2" };
        signInManager.GetTwoFactorAuthenticationUserAsync().Returns(otherUser);
        userManager.GetUserId(Arg.Any<ClaimsPrincipal>()).Returns("user-1");
        userManager.GetUserIdAsync(otherUser).Returns("user-2");
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var context = CreateMfaInProgressContext("user-1");
        context.Features.Set<IScopedLog>(log);

        var model = new LoginWith2Fa(signInManager)
        {
            PageContext = new PageContext { HttpContext = context }
        };

        var result = await model.OnPostAsync();

        var forbid = result.Should().BeOfType<ForbidResult>().Which;
        forbid.AuthenticationSchemes.Should().Contain(IdentityConstants.ApplicationScheme);
        await signInManager.DidNotReceive().SignOutAsync();
        log.HasWarning.Should().BeFalse();
        log.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
        log.EventOutcome.Should().Be("failed");
        log.EventReason.Should().Be("account_mismatch");
        var logs = log.GetLogs();
        logs["IdentityAuditUserId"].Should().Be("user-2");
        logs["IdentitySignInFailureStage"].Should().Be("TwoFactor");
        logger.ReceivedCalls().Should().ContainSingle(call =>
            call.GetMethodInfo().Name == nameof(ILogger.Log) &&
            Equals(call.GetArguments()[0], LogLevel.Warning) &&
            Equals(call.GetArguments()[1], HostingLogEvents.IdentitySignInFailed));
    }

    [Fact]
    public async Task OnPostAsync_When_LockedOut_Should_Clear_Cookie_SignOut_Audit_And_Redirect_To_Lockout()
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var logger = Substitute.For<ILogger>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);
        signInManager.Logger = logger;
        var user = new SampleUser { Id = "user-1" };
        signInManager.GetTwoFactorAuthenticationUserAsync().Returns(user);
        userManager.GetUserId(Arg.Any<ClaimsPrincipal>()).Returns("user-1");
        userManager.GetUserIdAsync(user).Returns("user-1");
        signInManager.TwoFactorAuthenticatorSignInAsync("123456", false, false).Returns(IdentitySignInResult.LockedOut);

        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var context = CreateMfaInProgressContext("user-1");
        context.Features.Set<IScopedLog>(log);
        var model = new LoginWith2Fa(signInManager)
        {
            Login2FaModel = new Login2FaModel { TwoFactorCode = "123456" },
            PageContext = new PageContext { HttpContext = context }
        };

        var result = await model.OnPostAsync();

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/User/Lockout");
        await signInManager.Received(1).SignOutAsync();
        context.Response.Headers.SetCookie.ToString().Should().Contain("InvalidCodeAttempts=;");
        log.EventId.Should().Be(HostingLogEvents.IdentityRevocation.Id);
        log.EventOutcome.Should().Be("forced");
        log.EventReason.Should().Be("lockout_sign_out");
        log.GetLogs()["IdentityAuditUserId"].Should().Be("user-1");
        logger.ReceivedCalls().Should().ContainSingle(call =>
            call.GetMethodInfo().Name == nameof(ILogger.Log) &&
            Equals(call.GetArguments()[0], LogLevel.Warning) &&
            Equals(call.GetArguments()[1], HostingLogEvents.IdentityRevocation));
    }

    [Theory]
    [DataInlineUnit(false, "Authenticator", "Invalid authenticator code.", null)]
    [DataInlineUnit(false, "Authenticator", "Invalid authenticator code.", "1")]
    [DataInlineUnit(true, "RecoveryCode", "Invalid recovery code.", null)]
    [DataInlineUnit(true, "RecoveryCode", "Invalid recovery code.", "1")]
    public async Task OnPostAsync_When_SecondFactor_Fails_Should_Audit_Stage_And_Track_Invalid_Attempt(
        bool useRecoveryCode, string expectedStage, string expectedError, string? existingAttemptCookie)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var user = new SampleUser { Id = "user-1" };
        signInManager.GetTwoFactorAuthenticationUserAsync().Returns(user);
        userManager.GetUserId(Arg.Any<ClaimsPrincipal>()).Returns(user.Id);
        userManager.GetUserIdAsync(user).Returns(user.Id);
        signInManager.TwoFactorAuthenticatorSignInAsync("123456", false, false).Returns(IdentitySignInResult.Failed);
        signInManager.TwoFactorRecoveryCodeSignInAsync("bad-code").Returns(IdentitySignInResult.Failed);

        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var context = CreateMfaInProgressContext(user.Id);
        if (existingAttemptCookie != null)
            context.Request.Headers.Cookie = $"InvalidCodeAttempts={existingAttemptCookie}";
        context.Features.Set<IScopedLog>(log);
        var model = new LoginWith2Fa(signInManager)
        {
            Login2FaModel = new Login2FaModel
            {
                UseRecoveryCode = useRecoveryCode,
                TwoFactorCode = useRecoveryCode ? "bad-code" : "123456"
            },
            PageContext = new PageContext { HttpContext = context }
        };

        var result = await model.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        var errors = model.ModelState[string.Empty]!.Errors.Select(error => error.ErrorMessage).ToArray();
        errors.Should().Contain(expectedError);
        if (existingAttemptCookie != null)
            errors.Should().Contain("Invalid code again? Try logging out and back in.");
        else
            errors.Should().ContainSingle();
        log.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
        log.EventOutcome.Should().Be("failed");
        log.EventReason.Should().Be("invalid_credentials");
        var logs = log.GetLogs();
        logs["IdentitySignInFailureStage"].Should().Be(expectedStage);
        logs["IdentityAuditUserId"].Should().Be(user.Id);
    }

    [Theory]
    [DataInlineUnit("12345")]
    [DataInlineUnit("1234567")]
    [DataInlineUnit("12345!")]
    [DataInlineUnit("12-34-5")]
    public async Task OnPostAsync_Should_Send_Malformed_Authenticator_Attempts_To_Identity_Once(string invalidCode)
    {
        using var users = CreateUserManager();
        var signIn = CreateSignInManager(users);
        var user = new SampleUser { Id = "user-1" };
        signIn.GetTwoFactorAuthenticationUserAsync().Returns(user);
        users.GetUserId(Arg.Any<ClaimsPrincipal>()).Returns(user.Id);
        users.GetUserIdAsync(user).Returns(user.Id);
        var page = new LoginWith2Fa(signIn)
        {
            Login2FaModel = new Login2FaModel { UseRecoveryCode = false, TwoFactorCode = invalidCode },
            PageContext = new PageContext { HttpContext = CreateMfaInProgressContext(user.Id) },
            Url = CreateUrlHelper()
        };
        signIn.TwoFactorAuthenticatorSignInAsync(Arg.Any<string>(), false, false).Returns(IdentitySignInResult.Failed);

        var result = await page.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        page.ModelState[string.Empty]!.Errors.Should().ContainSingle()
            .Which.ErrorMessage.Should().Be("Invalid authenticator code.");
        await signIn.Received(1).TwoFactorAuthenticatorSignInAsync(Arg.Any<string>(), false, false);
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
    public async Task OnPostAsync_Should_Forward_The_Code_To_Identity_And_Validate_ReturnUrl(
        string submittedCode, string? formReturnUrl, string? queryReturnUrl, string? expectedLocalRedirect)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var user = new SampleUser { Id = "user-1" };
        signInManager.GetTwoFactorAuthenticationUserAsync().Returns(user);
        userManager.GetUserId(Arg.Any<ClaimsPrincipal>()).Returns("user-1");
        userManager.GetUserIdAsync(user).Returns("user-1");
        signInManager.TwoFactorAuthenticatorSignInAsync(submittedCode, true, false).Returns(IdentitySignInResult.Success);

        var model = new LoginWith2Fa(signInManager)
        {
            Login2FaModel = new Login2FaModel { TwoFactorCode = submittedCode, RememberMe = true, ReturnUrl = formReturnUrl },
            PageContext = new PageContext { HttpContext = CreateMfaInProgressContext("user-1") },
            Url = CreateUrlHelper()
        };

        var result = await model.OnPostAsync(queryReturnUrl);

        await signInManager.Received(1).TwoFactorAuthenticatorSignInAsync(submittedCode, true, false);
        if (expectedLocalRedirect != null)
            result.Should().BeOfType<LocalRedirectResult>().Which.Url.Should().Be(expectedLocalRedirect);
        else
            result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Home");
    }

    [Theory]
    [DataInlineUnit("abcde-fghij")]
    [DataInlineUnit("  abcde-fghij  ")]
    public async Task Recovery_SignIn_Should_Trim_Whitespace_And_Preserve_The_Code_Separator(string submittedCode)
    {
        using var users = CreateUserManager();
        var signIn = CreateSignInManager(users);
        var user = new SampleUser { Id = "user-1" };
        signIn.GetTwoFactorAuthenticationUserAsync().Returns(user);
        users.GetUserId(Arg.Any<ClaimsPrincipal>()).Returns(user.Id);
        users.GetUserIdAsync(user).Returns(user.Id);
        signIn.TwoFactorRecoveryCodeSignInAsync("abcde-fghij").Returns(IdentitySignInResult.Success);
        var page = new LoginWith2Fa(signIn)
        {
            Login2FaModel = new Login2FaModel { UseRecoveryCode = true, TwoFactorCode = submittedCode },
            PageContext = new PageContext { HttpContext = CreateMfaInProgressContext(user.Id) },
            Url = CreateUrlHelper()
        };

        (await page.OnPostAsync()).Should().BeOfType<RedirectToPageResult>();
        await signIn.Received(1).TwoFactorRecoveryCodeSignInAsync("abcde-fghij");
        await signIn.DidNotReceiveWithAnyArgs().TwoFactorAuthenticatorSignInAsync(default!, default, default);
    }

    [Theory]
    [DataInlineUnit("expired-session")]
    [DataInlineUnit("locked-out")]
    public async Task Forced_SignOuts_With_DrnSignInManager_Should_Emit_Single_IdentityRevocation_Event(string scenario)
    {
        using var users = CreateUserManager();
        var authService = Substitute.For<IAuthenticationService>();
        var logger = Substitute.For<ILogger<DrnSignInManager<SampleUser>>>();
        logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        using var provider = new ServiceCollection().AddSingleton(authService).AddSingleton(AuthenticationClaimConfig.Default).BuildServiceProvider();
        var context = CreateMfaInProgressContext("user-1");
        context.RequestServices = provider;
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        context.Features.Set<IScopedLog>(log);
        var manager = CreateTestDrnSignInManager(users, context, logger);
        manager.SimulateTwoFactorLockedOut = scenario == "locked-out";

        var user = new SampleUser { Id = "user-1" };
        users.FindByIdAsync(user.Id).Returns(user);
        users.GetUserId(Arg.Any<ClaimsPrincipal>()).Returns(user.Id);
        users.GetUserIdAsync(user).Returns(user.Id);
        var pendingPrincipal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, user.Id)], IdentityConstants.TwoFactorUserIdScheme));
        authService.AuthenticateAsync(context, IdentityConstants.TwoFactorUserIdScheme).Returns(scenario == "expired-session"
            ? AuthenticateResult.NoResult()
            : AuthenticateResult.Success(new AuthenticationTicket(pendingPrincipal, IdentityConstants.TwoFactorUserIdScheme)));

        var model = new LoginWith2Fa(manager)
        {
            Login2FaModel = new Login2FaModel { TwoFactorCode = "123456" },
            PageContext = new PageContext { HttpContext = context }
        };

        var result = await model.OnPostAsync();

        if (scenario == "expired-session")
        {
            result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/User/Login");
            log.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
            log.EventReason.Should().Be("missing_two_factor_session");
            ((List<object>)log.GetLogs()["AdditionalEvents"]).Should().Equal(
                new ScopeEvent(HostingLogEvents.IdentityRevocation, "forced", "expired_two_factor_sign_out"));
        }
        else
        {
            result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/User/Lockout");
            log.EventId.Should().Be(HostingLogEvents.IdentityRevocation.Id);
            log.EventOutcome.Should().Be("forced");
            log.EventReason.Should().Be("lockout_sign_out");
            log.GetLogs().Should().NotContainKey("AdditionalEvents");
        }

        context.User.Identity!.IsAuthenticated.Should().BeFalse();
        CountLoggedEvents(logger, HostingLogEvents.IdentityRevocation).Should().Be(1);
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

}
