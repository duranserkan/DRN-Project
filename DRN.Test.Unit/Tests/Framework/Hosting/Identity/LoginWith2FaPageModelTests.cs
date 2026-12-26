using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using static DRN.Test.Unit.Tests.Framework.Hosting.Identity.IdentityUnitTestSupport;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging;
using IdentitySignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public class LoginWith2FaPageModelTests
{
    [Fact]
    public async Task Missing_Mfa_State_Should_Use_Page_Routing_For_Both_Handlers()
    {
        var context = new DefaultHttpContext();
        context.Request.PathBase = "/api";
        var model = new LoginWith2Fa(null!) { PageContext = new PageContext { HttpContext = context } };

        model.OnGet(false).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Account/Login");
        (await model.OnPostAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Account/Login");
    }

    [Fact]
    public async Task OnPostAsync_When_Pending_TwoFactor_Session_Expired_Should_SignOut_End_Challenge_And_Redirect_To_Login()
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var logger = Substitute.For<ILogger>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);
        signInManager.Logger = logger;
        signInManager.GetTwoFactorAuthenticationUserAsync().Returns((IdentityUser?)null);
        userManager.GetUserId(Arg.Is<ClaimsPrincipal>(principal => principal.Identity != null && principal.Identity.IsAuthenticated)).Returns("user-1");
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var context = CreateMfaInProgressContext("user-1");
        signInManager.When(x => x.SignOutAsync()).Do(_ => context.User = new ClaimsPrincipal(new ClaimsIdentity()));
        context.Features.Set<IScopedLog>(log);
        var model = new LoginWith2Fa(signInManager) { PageContext = new PageContext { HttpContext = context } };

        var result = await model.OnPostAsync();

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Account/Login");
        await signInManager.Received(1).SignOutAsync();
        userManager.Received(1).GetUserId(Arg.Is<ClaimsPrincipal>(principal => principal.Identity != null && principal.Identity.IsAuthenticated));
        model.ChallengesEnded.Should().Be(1);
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
        var otherUser = new IdentityUser { Id = "user-2" };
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
    public async Task OnPostAsync_When_LockedOut_Should_End_Challenge_SignOut_Audit_And_Redirect_To_Lockout()
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var logger = Substitute.For<ILogger>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);
        signInManager.Logger = logger;
        var user = new IdentityUser { Id = "user-1" };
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

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Account/Lockout");
        await signInManager.Received(1).SignOutAsync();
        model.ChallengesEnded.Should().Be(1);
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
    [DataInlineUnit(false, "Authenticator", "Invalid authenticator code.")]
    [DataInlineUnit(true, "RecoveryCode", "Invalid recovery code.")]
    public async Task OnPostAsync_When_SecondFactor_Fails_Should_Audit_Stage_And_Report_Invalid_Attempt(
        bool useRecoveryCode, string expectedStage, string expectedError)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var user = new IdentityUser { Id = "user-1" };
        signInManager.GetTwoFactorAuthenticationUserAsync().Returns(user);
        userManager.GetUserId(Arg.Any<ClaimsPrincipal>()).Returns(user.Id);
        userManager.GetUserIdAsync(user).Returns(user.Id);
        signInManager.TwoFactorAuthenticatorSignInAsync("123456", false, false).Returns(IdentitySignInResult.Failed);
        signInManager.TwoFactorRecoveryCodeSignInAsync("bad-code").Returns(IdentitySignInResult.Failed);

        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var context = CreateMfaInProgressContext(user.Id);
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
        errors.Should().Equal(expectedError);
        model.InvalidAttempts.Should().Be(1);
        model.ChallengesEnded.Should().Be(0);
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
        var user = new IdentityUser { Id = "user-1" };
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
    [DataInlineUnit("123 456", "/orders/current", null, "/orders/current")]
    [DataInlineUnit("123-456", "", "/orders/current", "/orders/current")]
    [DataInlineUnit("123456", "https://evil.example", null, null)]
    [DataInlineUnit("123456", "~/orders?view=open", null, "~/orders?view=open")]
    [DataInlineUnit("123456", "//example.test", null, null)]
    [DataInlineUnit("123456", "/\\example.test", null, null)]
    public async Task OnPostAsync_Should_Forward_The_Code_To_Identity_And_Validate_ReturnUrl(
        string submittedCode, string? formReturnUrl, string? queryReturnUrl, string? expectedLocalRedirect)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var user = new IdentityUser { Id = "user-1" };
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
        model.ChallengesEnded.Should().Be(1);
        if (expectedLocalRedirect != null)
            result.Should().BeOfType<LocalRedirectResult>().Which.Url.Should().Be(expectedLocalRedirect);
        else
            result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Dashboard");
    }

    [Theory]
    [DataInlineUnit("abcde-fghij")]
    [DataInlineUnit("  abcde-fghij  ")]
    public async Task Recovery_SignIn_Should_Trim_Whitespace_And_Preserve_The_Code_Separator(string submittedCode)
    {
        using var users = CreateUserManager();
        var signIn = CreateSignInManager(users);
        var user = new IdentityUser { Id = "user-1" };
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
        var logger = Substitute.For<ILogger<DrnSignInManager<IdentityUser>>>();
        logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        using var provider = new ServiceCollection().AddSingleton(authService).AddSingleton(AuthenticationClaimConfig.Default).BuildServiceProvider();
        var context = CreateMfaInProgressContext("user-1");
        context.RequestServices = provider;
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        context.Features.Set<IScopedLog>(log);
        var manager = CreateTestDrnSignInManager(users, context, logger);
        manager.SimulateTwoFactorLockedOut = scenario == "locked-out";

        var user = new IdentityUser { Id = "user-1" };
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
            result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Account/Login");
            log.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
            log.EventReason.Should().Be("missing_two_factor_session");
            ((List<object>)log.GetLogs()["AdditionalEvents"]).Should().Equal(
                new ScopeEvent(HostingLogEvents.IdentityRevocation, "forced", "expired_two_factor_sign_out"));
        }
        else
        {
            result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Account/Lockout");
            log.EventId.Should().Be(HostingLogEvents.IdentityRevocation.Id);
            log.EventOutcome.Should().Be("forced");
            log.EventReason.Should().Be("lockout_sign_out");
            log.GetLogs().Should().NotContainKey("AdditionalEvents");
        }

        context.User.Identity!.IsAuthenticated.Should().BeFalse();
        CountLoggedEvents(logger, HostingLogEvents.IdentityRevocation).Should().Be(1);
    }

    private sealed class LoginWith2Fa(SignInManager<IdentityUser> manager) : LoginWith2FaPageModel<IdentityUser>(manager)
    {
        protected override string LoginPageName => "/Account/Login";
        protected override string LockoutPageName => "/Account/Lockout";
        protected override string HomePageName => "/Dashboard";
        internal int ChallengesEnded { get; private set; }
        internal int InvalidAttempts { get; private set; }
        protected override void OnChallengeEnded() => ChallengesEnded++;
        protected override void OnInvalidCode() => InvalidAttempts++;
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
