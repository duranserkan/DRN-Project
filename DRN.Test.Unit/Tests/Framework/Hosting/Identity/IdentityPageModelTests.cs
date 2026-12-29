using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Scope;
using static DRN.Test.Unit.Tests.Framework.Hosting.Identity.IdentityPageTestSupport;
using static DRN.Test.Unit.Tests.Framework.Hosting.Identity.IdentityUnitTestSupport;
using DRN.Test.Utils.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using IdentitySignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public class IdentityPageModelTests
{
    [Theory]
    [DataInlineUnit(true, false, false, null, false)]
    [DataInlineUnit(true, true, false, null, false)]
    [DataInlineUnit(true, true, false, MfaClaimValues.MfaInProgress, false)]
    [DataInlineUnit(true, true, true, null, true)]
    [DataInlineUnit(false, true, false, MfaClaimValues.MfaSetupRequired, false)]
    [DataInlineUnit(false, true, false, null, true)]
    public void Login_And_Continuation_Should_Redirect_Only_When_Mfa_Policy_Is_Met(
        bool mfaEnforced, bool authenticated, bool mfaCompleted, string? mfaState, bool shouldRedirectHome)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var model = new LoginModel(signInManager, CreateAuthorizationOptions(mfaEnforced), TimeProvider.System, AuthenticationClaimConfig.Default)
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { User = CreatePrincipal(authenticated, mfaCompleted, mfaState) } },
            Url = CreateUrlHelper()
        };

        const string target = "/orders/current?tab=items&sort=date";
        var result = model.OnGet(target);

        if (shouldRedirectHome)
        {
            result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Dashboard");
            model.OnGetContinue(target).Should().BeOfType<LocalRedirectResult>().Which.Url.Should().Be(target);
            model.OnGetContinue("//outside.invalid").Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Dashboard");
        }
        else
        {
            result.Should().BeOfType<PageResult>();
            model.Input.ReturnUrl.Should().Be(target);
            model.RequiresSameSiteEntry.Should().BeTrue();
            model.OnGetContinue(target).Should().BeOfType<PageResult>();
            model.RequiresSameSiteEntry.Should().BeFalse();
            model.Input.ReturnUrl.Should().Be(target);
            model.Request.Headers["Sec-Fetch-Site"] = "cross-site";
            model.OnGet("https://outside.invalid/").Should().BeOfType<PageResult>();
            model.Input.ReturnUrl.Should().BeEmpty();
            model.RequiresSameSiteEntry.Should().BeTrue();
            model.OnGetContinue(target).Should().BeOfType<PageResult>();
            model.RequiresSameSiteEntry.Should().BeTrue();
            model.Request.Headers["Sec-Fetch-Site"] = "same-origin";
            model.OnGet(target).Should().BeOfType<PageResult>();
            model.RequiresSameSiteEntry.Should().BeFalse();
            model.OnGetContinue(target).Should().BeOfType<PageResult>();
            model.RequiresSameSiteEntry.Should().BeFalse();
            model.Input.ReturnUrl.Should().Be(target);
        }
    }

    [Fact]
    public async Task Login_OnPost_Should_Use_TUser_Overload_Single_Hash_And_5m_NonRefreshable_MfaInProgress_Cookie()
    {
        var now = new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(now);
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var user = new IdentityUser { Id = "u1", UserName = "renamed-account", Email = "user@example.com" };
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        signInManager.CanSignInAsync(user).Returns(true);
        userManager.GetTwoFactorEnabledAsync(user).Returns(true);
        signInManager.PasswordSignInAsync(user, "Password!1", true, true).Returns(IdentitySignInResult.TwoFactorRequired);

        AuthenticationProperties? issuedProperties = null;
        signInManager.SignInAsync(user, Arg.Do<AuthenticationProperties>(props => issuedProperties = props), MfaClaimValues.MfaInProgress)
            .Returns(Task.CompletedTask);

        var model = new LoginModel(signInManager, CreateAuthorizationOptions(true), clock, AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = "user@example.com", Password = "Password!1", RememberMe = true, ReturnUrl = "/orders/current" },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() },
            Url = CreateUrlHelper()
        };

        var result = await model.OnPostAsync();

        var redirect = result.Should().BeOfType<RedirectToPageResult>().Which;
        redirect.PageName.Should().Be("/Account/VerifyMfa");
        await signInManager.Received(1).PasswordSignInAsync(user, "Password!1", true, true);
        await signInManager.DidNotReceive().PasswordSignInAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>());
        await userManager.DidNotReceive().CheckPasswordAsync(Arg.Any<IdentityUser>(), Arg.Any<string>());
        issuedProperties.Should().NotBeNull();
        issuedProperties!.AllowRefresh.Should().BeFalse();
        issuedProperties.IsPersistent.Should().BeFalse();
        issuedProperties.ExpiresUtc.Should().Be(now.AddMinutes(5));
    }

    [Theory]
    [DataInlineUnit(false, false)]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(true, true)]
    public async Task Stock_Manager_Should_Audit_Confirmed_Password_Failures_Once(bool enrolled, bool lockedOut)
    {
        using var users = CreateUserManager();
        var manager = CreateSignInManager(users);
        var logger = Substitute.For<ILogger>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);
        manager.Logger = logger;
        var user = new IdentityUser { Id = "u1" };
        const string email = "user@example.com";
        users.FindByEmailAsync(email).Returns(user);
        users.GetUserIdAsync(user).Returns(user.Id);
        manager.CanSignInAsync(user).Returns(true);
        users.GetTwoFactorEnabledAsync(user).Returns(enrolled);
        var failure = lockedOut ? IdentitySignInResult.LockedOut : IdentitySignInResult.Failed;
        manager.PasswordSignInAsync(user, "wrong", false, true).Returns(failure);
        manager.CheckPasswordSignInAsync(user, "wrong", true).Returns(failure);
        var page = new LoginModel(manager, CreateAuthorizationOptions(true), TimeProvider.System, AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = email, Password = "wrong" },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        (await page.OnPostAsync()).Should().BeOfType<PageResult>();
        CountLoggedEvents(logger, HostingLogEvents.IdentityAccountLockedOut).Should().Be(lockedOut ? 1 : 0);
        CountLoggedEvents(logger, HostingLogEvents.IdentitySignInFailed).Should().Be(lockedOut ? 0 : 1);
    }

    [Fact]
    public async Task Mandatory_Mfa_Should_Clear_A_Stock_Remembered_Client_And_Challenge_On_Retry()
    {
        using var users = CreateUserManager();
        var manager = CreateSignInManager(users);
        var user = new IdentityUser();
        const string email = "user@example.com";
        users.FindByEmailAsync(email).Returns(user);
        users.GetTwoFactorEnabledAsync(user).Returns(true);
        manager.CanSignInAsync(user).Returns(true);
        manager.IsTwoFactorClientRememberedAsync(user).Returns(true, false);
        manager.PasswordSignInAsync(user, "Password!1", false, true).Returns(IdentitySignInResult.TwoFactorRequired);
        LoginModel Login() => new(manager, CreateAuthorizationOptions(true), TimeProvider.System, AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = email, Password = "Password!1" },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() },
            Url = CreateUrlHelper()
        };

        (await Login().OnPostAsync()).Should().BeOfType<PageResult>();
        await manager.Received(1).ForgetTwoFactorClientAsync();
        await manager.DidNotReceive().PasswordSignInAsync(user, "Password!1", false, true);
        (await Login().OnPostAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Account/VerifyMfa");
    }

    [Fact]
    public async Task Phone_Only_Confirmation_Should_Not_Request_An_Email_Resend()
    {
        using var users = CreateUserManager();
        var manager = CreateSignInManager(users);
        manager.Options.SignIn.RequireConfirmedPhoneNumber = true;
        var user = new IdentityUser();
        const string email = "user@example.com";
        users.FindByEmailAsync(email).Returns(user);
        manager.CanSignInAsync(user).Returns(false);
        users.CheckPasswordAsync(user, "Password!1").Returns(true);
        var page = new LoginModel(manager, CreateAuthorizationOptions(true), TimeProvider.System, AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = email, Password = "Password!1" },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };
        (await page.OnPostAsync()).Should().BeOfType<PageResult>();
        page.ModelState[string.Empty]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().EndWith("your phone number.");
        await users.DidNotReceive().IsEmailConfirmedAsync(user);
    }

    [Theory]
    [DataInlineUnit(false, IdentityEmailAdmission.Acknowledged, "stored@example.com", "Invalid login attempt.", false)]
    [DataInlineUnit(true, IdentityEmailAdmission.Acknowledged, "stored@example.com", "Confirmation is required to log in. Please confirm your email.", false)]
    [DataInlineUnit(true, IdentityEmailAdmission.QueueUnavailable, "stored@example.com", "We couldn't queue the confirmation email. Try signing in again later.", false)]
    [DataInlineUnit(true, IdentityEmailAdmission.QueueUnavailable, "stored@example.com", "We couldn't queue the confirmation email. Try signing in again later.", true)]
    [DataInlineUnit(true, IdentityEmailAdmission.InvalidEmail, null, "We couldn't send a confirmation email for this account.", false)]
    [DataInlineUnit(true, IdentityEmailAdmission.InvalidEmail, "invalid", "We couldn't send a confirmation email for this account.", false)]
    public async Task Login_OnPost_When_CanSignIn_Is_False_Should_Check_Password_Once_Before_Confirmation_Errors(
        DrnTestContextUnit services, bool passwordValid, IdentityEmailAdmission admission, string? storedEmail, string expectedMessage, bool boosted)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var user = new IdentityUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        signInManager.CanSignInAsync(user).Returns(false);
        userManager.IsLockedOutAsync(user).Returns(false);
        userManager.CheckPasswordAsync(user, "Password!1").Returns(passwordValid);
        userManager.SupportsUserLockout.Returns(true);
        userManager.GetLockoutEnabledAsync(user).Returns(true);
        userManager.AccessFailedAsync(user).Returns(IdentityResult.Success);
        userManager.IsEmailConfirmedAsync(user).Returns(false);
        userManager.IsPhoneNumberConfirmedAsync(user).Returns(true);

        signInManager.Options.SignIn.RequireConfirmedEmail = true;
        userManager.GetEmailAsync(user).Returns(storedEmail);
        var queue = new RegistrationEmailQueue();
        var queueUnavailable = admission == IdentityEmailAdmission.QueueUnavailable;
        if (queueUnavailable) queue.Requests.Complete();
        services.ServiceCollection.AddSingleton(queue);
        var log = Substitute.For<IScopedLog>();
        ScopeContext.InitializeForTest(services, scopedLog: log);
        var model = new LoginModel(signInManager, CreateAuthorizationOptions(true), TimeProvider.System, AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = "user@example.com", Password = "Password!1" },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        if (boosted) model.Request.Headers["HX-Request"] = "true";
        var result = await model.OnPostAsync();

        if (boosted)
        {
            result.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
            ScopeContext.Problem.Detail.Should().Be(expectedMessage);
        }
        else
        {
            result.Should().BeOfType<PageResult>();
            model.ModelState[string.Empty]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(expectedMessage);
            model.Response.StatusCode.Should().Be(queueUnavailable ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status200OK);
        }
        await userManager.Received(1).CheckPasswordAsync(user, "Password!1");
        await signInManager.DidNotReceive().PasswordSignInAsync(Arg.Any<IdentityUser>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>());
        var recipients = new List<string>();
        queue.Requests.Complete();
        await queue.Requests.RunAsync((request, _) =>
        {
            request.Key.IsRecovery.Should().BeFalse();
            recipients.Add(request.Email);
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan, cancellationToken: TestContext.Current.CancellationToken);
        if (passwordValid && admission == IdentityEmailAdmission.Acknowledged) recipients.Should().Equal(storedEmail!);
        else recipients.Should().BeEmpty();
        log.Received(admission == IdentityEmailAdmission.InvalidEmail ? 1 : 0)
            .AddWarning("Confirmation email skipped because the stored address is missing or invalid.");
        if (passwordValid)
            await userManager.DidNotReceive().AccessFailedAsync(user);
        else
            await userManager.Received(1).AccessFailedAsync(user);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Login_OnPost_When_Disallowed_Account_Is_Locked_Out_Should_Audit_And_Return_A_Generic_Error(
        DrnTestContextUnit services, bool alreadyLockedOut)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var logger = Substitute.For<ILogger>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);
        signInManager.Logger = logger;
        var user = new IdentityUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        userManager.GetUserIdAsync(user).Returns(user.Id);
        signInManager.CanSignInAsync(user).Returns(false);
        userManager.SupportsUserLockout.Returns(true);
        userManager.GetLockoutEnabledAsync(user).Returns(true);
        userManager.CheckPasswordAsync(user, "Password!1").Returns(false);
        userManager.AccessFailedAsync(user).Returns(IdentityResult.Success);
        if (alreadyLockedOut)
            userManager.IsLockedOutAsync(user).Returns(true);
        else
            userManager.IsLockedOutAsync(user).Returns(false, true);

        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        ScopeContext.InitializeForTest(services, scopedLog: log);
        var http = new DefaultHttpContext { RequestServices = services };
        http.Features.Set<IScopedLog>(log);
        var model = new LoginModel(signInManager, CreateAuthorizationOptions(true), TimeProvider.System, AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = "user@example.com", Password = "Password!1" },
            PageContext = new PageContext { HttpContext = http }
        };

        var result = await model.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        await userManager.Received(alreadyLockedOut ? 0 : 1).CheckPasswordAsync(user, "Password!1");
        await userManager.Received(alreadyLockedOut ? 0 : 1).AccessFailedAsync(user);
        log.HasWarning.Should().BeFalse();
        log.EventId.Should().Be(HostingLogEvents.IdentityAccountLockedOut.Id);
        log.EventOutcome.Should().Be("locked_out");
        log.EventReason.Should().Be("account_locked_out");
        var logs = log.GetLogs();
        logs["IdentityAuditUserId"].Should().Be(user.Id);
        System.Text.Json.JsonSerializer.Serialize(logs).Should().NotContain(user.Email!);
        logger.ReceivedCalls().Should().ContainSingle(call =>
            call.GetMethodInfo().Name == nameof(ILogger.Log) &&
            Equals(call.GetArguments()[0], LogLevel.Warning) &&
            Equals(call.GetArguments()[1], HostingLogEvents.IdentityAccountLockedOut));
    }

    [Theory]
    [DataInlineUnit("unknown-account", "unknown_account", false)]
    [DataInlineUnit("disallowed-not-allowed", "not_allowed", true)]
    [DataInlineUnit("disallowed-wrong-password", "invalid_credentials", true)]
    public async Task Login_OnPost_Should_Record_SignIn_Failure_Metadata_Without_Logging_Email(
        DrnTestContextUnit services, string scenario, string expectedReason, bool expectsUserId)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var logger = Substitute.For<ILogger>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);
        signInManager.Logger = logger;
        const string email = "user@example.com";
        var user = new IdentityUser { Id = "u1", Email = email, UserName = email };
        userManager.FindByEmailAsync(email).Returns(scenario == "unknown-account" ? null : user);
        userManager.GetUserIdAsync(user).Returns(user.Id);
        signInManager.CanSignInAsync(user).Returns(false);
        userManager.IsLockedOutAsync(user).Returns(false);
        userManager.CheckPasswordAsync(user, "Password!1").Returns(scenario == "disallowed-not-allowed");
        userManager.SupportsUserLockout.Returns(true);
        userManager.GetLockoutEnabledAsync(user).Returns(true);
        userManager.AccessFailedAsync(user).Returns(IdentityResult.Success);
        userManager.IsEmailConfirmedAsync(user).Returns(true);

        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        ScopeContext.InitializeForTest(services, scopedLog: log);
        var http = new DefaultHttpContext { RequestServices = services };
        http.Features.Set<IScopedLog>(log);
        var model = new LoginModel(signInManager, CreateAuthorizationOptions(true), TimeProvider.System, AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = email, Password = "Password!1" },
            PageContext = new PageContext { HttpContext = http }
        };

        var result = await model.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        log.HasWarning.Should().BeFalse();
        log.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
        log.EventOutcome.Should().Be("failed");
        log.EventReason.Should().Be(expectedReason);
        var logs = log.GetLogs();
        logs["IdentitySignInFailureStage"].Should().Be("Password");
        if (expectsUserId)
            logs["IdentityAuditUserId"].Should().Be(user.Id);
        else
            logs.Should().NotContainKey("IdentityAuditUserId");
        System.Text.Json.JsonSerializer.Serialize(logs).Should().NotContain(email);
        logger.ReceivedCalls().Should().ContainSingle(call =>
            call.GetMethodInfo().Name == nameof(ILogger.Log) &&
            Equals(call.GetArguments()[0], LogLevel.Warning) &&
            Equals(call.GetArguments()[1], HostingLogEvents.IdentitySignInFailed));
    }

    [Fact]
    public async Task Login_OnPost_Without_TwoFactor_Should_Check_Password_Once_And_Issue_5m_NonRefreshable_Setup_Cookie()
    {
        var now = new DateTimeOffset(2026, 12, 4, 17, 5, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(now);
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var user = new IdentityUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        signInManager.CanSignInAsync(user).Returns(true);
        userManager.GetTwoFactorEnabledAsync(user).Returns(false);
        signInManager.CheckPasswordSignInAsync(user, "Password!1", true).Returns(IdentitySignInResult.Success);

        AuthenticationProperties? issuedProperties = null;
        signInManager.SignInAsync(user, Arg.Do<AuthenticationProperties>(props => issuedProperties = props), MfaClaimValues.MfaSetupRequired)
            .Returns(Task.CompletedTask);

        var model = new LoginModel(signInManager, CreateAuthorizationOptions(true), clock, AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = "user@example.com", Password = "Password!1" },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await model.OnPostAsync();

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Account/SetupMfa");
        await signInManager.Received(1).CheckPasswordSignInAsync(user, "Password!1", true);
        await userManager.DidNotReceive().CheckPasswordAsync(Arg.Any<IdentityUser>(), Arg.Any<string>());
        issuedProperties.Should().NotBeNull();
        issuedProperties!.AllowRefresh.Should().BeFalse();
        issuedProperties.IsPersistent.Should().BeFalse();
        issuedProperties.ExpiresUtc.Should().Be(now.AddMinutes(5));
    }

    [Theory]
    [DataInlineUnit(true, "/orders/current")]
    [DataInlineUnit(false, "/orders/current")]
    [DataInlineUnit(false, "https://example.org/")]
    public async Task Password_Only_Success_Should_Respect_The_Global_Policy(bool enforceMfa, string returnUrl)
    {
        using var users = CreateUserManager();
        var signIn = CreateSignInManager(users);
        const string email = "user@example.com";
        var user = new IdentityUser { Email = email };
        users.FindByEmailAsync(email).Returns(user);
        signIn.CanSignInAsync(user).Returns(true);
        users.GetTwoFactorEnabledAsync(user).Returns(true);
        signIn.PasswordSignInAsync(user, "Password!1", false, true).Returns(IdentitySignInResult.Success);
        var page = new LoginModel(signIn, CreateAuthorizationOptions(enforceMfa), TimeProvider.System,
            AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = email, Password = "Password!1", ReturnUrl = returnUrl },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() },
            Url = CreateUrlHelper()
        };

        var result = await page.OnPostAsync();

        if (enforceMfa)
        {
            result.Should().BeOfType<PageResult>();
            page.ModelState.IsValid.Should().BeFalse();
            await signIn.Received(1).SignOutAsync();
        }
        else
        {
            await signIn.DidNotReceive().SignOutAsync();
            if (page.Url.IsLocalUrl(returnUrl))
                result.Should().BeOfType<LocalRedirectResult>().Which.Url.Should().Be(returnUrl);
            else
                result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Dashboard");
        }
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Provisioning_Should_Publish_The_Replacement_Cookie_And_Audit_Only_After_Commit(bool failCommit)
    {
        var store = Substitute.For<IIdentityAttemptStore<IdentityUser>>();
        using var users = IdentityManagerSubstitutes.CreateUserManager(store);
        var manager = CreateSignInManager(users);
        var user = new IdentityUser { Id = "user-1" };
        var original = CreatePrincipal(true, false, MfaClaimValues.MfaSetupRequired);
        var replacement = CreatePrincipal(true, false, null);
        var properties = new AuthenticationProperties { AllowRefresh = false, ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) };
        var ticket = new AuthenticationTicket(original, properties, IdentityConstants.ApplicationScheme);
        var authentication = Substitute.For<IAuthenticationService>();
        using var services = new ServiceCollection().AddSingleton(authentication).AddSingleton(AuthenticationClaimConfig.Default)
            .AddSingleton<IUserStore<IdentityUser>>(store).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services, User = original };
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        http.Features.Set<IScopedLog>(log);
        authentication.AuthenticateAsync(http, ticket.AuthenticationScheme).Returns(AuthenticateResult.Success(ticket));
        users.SupportsUserSecurityStamp.Returns(true);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.GetAuthenticatorKeyAsync(user).Returns((string?)null, "NEWKEY");
        users.ResetAuthenticatorKeyAsync(user).Returns(IdentityResult.Success);
        manager.ValidateSecurityStampAsync(original).Returns(user);
        manager.CreateUserPrincipalAsync(user).Returns(CreatePrincipal(true, false, null), replacement);

        var prepared = false;
        var publishedBeforeCommit = false;
        store.ExecuteAttemptAsync(user, Arg.Any<Func<Task<AuthenticatorProvision>>>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var result = await call.Arg<Func<Task<AuthenticatorProvision>>>()();
                prepared = result.Result.Succeeded && result.Key == "NEWKEY";
                publishedBeforeCommit = log.Event != null ||
                    authentication.ReceivedCalls().Any(item => item.GetMethodInfo().Name == nameof(IAuthenticationService.SignInAsync));
                if (failCommit) throw new InvalidOperationException("Commit failed.");
                return result;
            });

        var provision = await IdentityMfaPolicy.GetOrCreateAuthenticatorKeyAsync(http, manager, user);

        prepared.Should().BeTrue();
        publishedBeforeCommit.Should().BeFalse();
        provision.Result.Succeeded.Should().Be(!failCommit);
        log.EventReason.Should().Be(failCommit ? "authenticator_provisioning_unavailable" : "shared_key_generated");
        if (failCommit)
        {
            provision.Result.Errors.Should().ContainSingle().Which.Code.Should().Be("AuthenticatorProvisioningUnavailable");
            provision.Key.Should().BeNull();
            await authentication.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
            return;
        }

        provision.Key.Should().Be("NEWKEY");
        MfaPrincipal.HasState(replacement, MfaClaimValues.MfaSetupRequired).Should().BeTrue();
        await authentication.Received(1).SignInAsync(http, ticket.AuthenticationScheme, replacement, properties);
    }

    [Theory]
    [DataInlineUnit("stale-stamp")]
    [DataInlineUnit("different-issuer")]
    [DataInlineUnit("different-user")]
    [DataInlineUnit("different-user-after-reset")]
    [DataInlineUnit("store-failure")]
    [DataInlineUnit("store-exception")]
    public async Task EnableAuthenticator_Should_Sign_Out_Only_Rejected_Setup_Sessions(string scenario)
    {
        using var users = CreateUserManager();
        var store = ConfigureFactorAttempts(users);
        var user = new IdentityUser { Id = "user-1" };
        var principal = CreatePrincipal(true, false, MfaClaimValues.MfaSetupRequired);
        var options = new IdentityOptions();
        ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(options.ClaimsIdentity.SecurityStampClaimType, "issued"));
        var authentication = Substitute.For<IAuthenticationService>();
        using var services = new ServiceCollection().AddSingleton(authentication).AddSingleton<IUserStore<IdentityUser>>(store)
            .AddSingleton(AuthenticationClaimConfig.Default).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services, User = principal };
        var ticket = new AuthenticationTicket(principal, IdentityConstants.ApplicationScheme);
        authentication.AuthenticateAsync(http, ticket.AuthenticationScheme).Returns(AuthenticateResult.Success(ticket));
        users.SupportsUserTwoFactor.Returns(true);
        users.SupportsUserAuthenticatorKey.Returns(true);
        users.SupportsUserSecurityStamp.Returns(true);
        users.GetUserAsync(principal).Returns(user);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.GetSecurityStampAsync(user).Returns(scenario == "stale-stamp" ? "rotated" : "issued");
        var factory = Substitute.For<IUserClaimsPrincipalFactory<IdentityUser>>();
        ClaimsPrincipal Account(string id, string issuer = ClaimsIdentity.DefaultIssuer) => new(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, id, ClaimValueTypes.String, issuer)], ticket.AuthenticationScheme));
        var candidate = scenario switch
        {
            "different-user" => Account("other"),
            "different-issuer" => Account(user.Id, "other"),
            _ => Account(user.Id)
        };
        factory.CreateAsync(user).Returns(candidate, Account("other"));
        var manager = new DrnSignInManager<IdentityUser>(users, Substitute.For<IHttpContextAccessor>(), factory,
            Options.Create(options), Substitute.For<ILogger<DrnSignInManager<IdentityUser>>>(),
            Substitute.For<IAuthenticationSchemeProvider>(), Substitute.For<IUserConfirmation<IdentityUser>>(),
            AuthenticationClaimConfig.Default) { Context = http };
        users.ResetAuthenticatorKeyAsync(user).Returns(scenario switch
        {
            "store-exception" => Task.FromException<IdentityResult>(new TimeoutException()),
            "different-user-after-reset" => Task.FromResult(IdentityResult.Success),
            _ => Task.FromResult(IdentityResult.Failed(users.ErrorDescriber.ConcurrencyFailure()))
        });
        var page = new EnableAuthenticator(manager, CreateAuthorizationOptions(true), AuthenticationClaimConfig.Default)
        {
            PageContext = new PageContext { HttpContext = http }
        };

        (await page.OnGetAsync()).Should().BeOfType<PageResult>();
        page.SharedKey.Should().BeEmpty();
        await users.DidNotReceive().ResetAuthenticatorKeyAsync(user);
        var result = await page.OnPostStartAsync();

        await users.Received(1).GetSecurityStampAsync(user);
        await authentication.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
        if (scenario is "store-failure" or "store-exception")
        {
            result.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
            await authentication.DidNotReceiveWithAnyArgs().SignOutAsync(default!, default, default);
            await users.Received(1).ResetAuthenticatorKeyAsync(user);
            return;
        }

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Account/Login");
        await authentication.Received(1).SignOutAsync(http, ticket.AuthenticationScheme, null);
        await users.Received(scenario == "different-user-after-reset" ? 1 : 0).ResetAuthenticatorKeyAsync(user);
    }

    [Fact]
    public void Mfa_Pages_Should_Inherit_The_Restricted_Identity_Policies()
    {
        var enrollment = typeof(EnableAuthenticatorPageModel<IdentityUser>).GetCustomAttribute<AuthorizeAttribute>();
        var challenge = typeof(LoginWith2FaPageModel<IdentityUser>).GetCustomAttribute<AuthorizeAttribute>();

        (enrollment?.Policy).Should().Be(IdentityMfaPolicy.BrowserEnrollment);
        (challenge?.Policy).Should().Be(IdentityMfaPolicy.Challenge);
    }

    [Theory]
    [DataInlineUnit(typeof(LoginPageModel<IdentityUser>), nameof(LoginPageModel<IdentityUser>.Input))]
    [DataInlineUnit(typeof(ResendConfirmationEmailPageModel<IdentityUser>), nameof(ResendConfirmationEmailPageModel<IdentityUser>.Email))]
    [DataInlineUnit(typeof(EnableAuthenticatorPageModel<IdentityUser>), nameof(EnableAuthenticatorPageModel<IdentityUser>.QrCodeVerify))]
    [DataInlineUnit(typeof(LoginWith2FaPageModel<IdentityUser>), nameof(LoginWith2FaPageModel<IdentityUser>.Login2FaModel))]
    public void Account_Pages_Should_Require_Form_Input(Type page, string property) =>
        page.GetProperty(property)!.GetCustomAttribute<FromFormAttribute>().Should().NotBeNull();

    [Theory]
    [DataInlineUnit(typeof(LoginPageModel<IdentityUser>))]
    [DataInlineUnit(typeof(EnableAuthenticatorPageModel<IdentityUser>))]
    [DataInlineUnit(typeof(LoginWith2FaPageModel<IdentityUser>))]
    public void Mfa_Pages_Should_Disable_Response_Caching(Type page)
    {
        var responseCache = page.GetCustomAttribute<ResponseCacheAttribute>();

        responseCache.Should().NotBeNull();
        responseCache!.Duration.Should().Be(0);
        responseCache.Location.Should().Be(ResponseCacheLocation.None);
        responseCache.NoStore.Should().BeTrue();
    }

    [Theory]
    [DataInlineUnit("unknown-account", 1)]
    [DataInlineUnit("disallowed-locked-out", 1)]
    [DataInlineUnit("disallowed-passwordless", 1)]
    [DataInlineUnit("disallowed-with-password", 0)]
    public async Task Login_OnPost_Should_Run_Dummy_Hash_For_Unknown_LockedOut_And_Passwordless_Unconfirmed_Accounts(
        DrnTestContextUnit services, string scenario, int expectedDummyHashes)
    {
        var hasher = Substitute.For<IPasswordHasher<IdentityUser>>();
        hasher.HashPassword(Arg.Any<IdentityUser>(), Arg.Any<string>()).Returns("dummy-hash");
        var store = Substitute.For<IUserPasswordStore<IdentityUser>, IUserLockoutStore<IdentityUser>>();
        using var userManager = IdentityManagerSubstitutes.CreateUserManager(store);
        var signInManager = CreateSignInManager(userManager);
        services.ServiceCollection.AddSingleton(hasher);
        ScopeContext.InitializeForTest(services);

        var user = new IdentityUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
        userManager.FindByEmailAsync("user@example.com").Returns(scenario == "unknown-account" ? null : user);
        userManager.GetUserIdAsync(user).Returns(user.Id);
        signInManager.CanSignInAsync(user).Returns(false);
        userManager.SupportsUserLockout.Returns(true);
        userManager.SupportsUserPassword.Returns(true);
        userManager.GetLockoutEnabledAsync(user).Returns(true);
        userManager.IsLockedOutAsync(user).Returns(scenario == "disallowed-locked-out");
        userManager.CheckPasswordAsync(user, "Password!1").Returns(false);
        userManager.HasPasswordAsync(user).Returns(scenario == "disallowed-with-password");
        userManager.AccessFailedAsync(user).Returns(IdentityResult.Success);

        var model = new LoginModel(signInManager, CreateAuthorizationOptions(true), TimeProvider.System, AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = "user@example.com", Password = "Password!1" },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await model.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        hasher.Received(expectedDummyHashes).HashPassword(Arg.Any<IdentityUser>(), Arg.Any<string>());
    }

    [Theory]
    [DataInlineUnit]
    public async Task Login_MfaRequired_Forced_SignOut_With_DrnSignInManager_Should_Emit_Single_IdentityRevocation_Event(DrnTestContextUnit services)
    {
        using var fixture = CreateForcedSignOutFixture(services, mfaCompleted: false, mfaState: null);
        fixture.Manager.SimulateSingleFactorSuccess = true;
        fixture.Users.FindByEmailAsync("user@example.com").Returns(fixture.User);
        fixture.Users.GetTwoFactorEnabledAsync(fixture.User).Returns(true);
        var page = new LoginModel(fixture.Manager, CreateAuthorizationOptions(true), TimeProvider.System, AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = "user@example.com", Password = "Password!1" },
            PageContext = new PageContext { HttpContext = fixture.Http }
        };

        (await page.OnPostAsync()).Should().BeOfType<PageResult>();

        fixture.Log.EventId.Should().Be(HostingLogEvents.IdentitySignInFailed.Id);
        fixture.Log.EventReason.Should().Be("mfa_required");
        ((List<object>)fixture.Log.GetLogs()["AdditionalEvents"]).Should().Equal(
            new ScopeEvent(HostingLogEvents.IdentityRevocation, "forced", "mfa_required_sign_out"));
        fixture.AssertSingleRevocationAndSignedOut();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task EnableAuthenticator_Forced_SignOuts_With_DrnSignInManager_Should_Emit_Single_IdentityRevocation_Event(
        DrnTestContextUnit services, bool verifyEnrollment)
    {
        using var fixture = CreateForcedSignOutFixture(services, mfaCompleted: false, mfaState: MfaClaimValues.MfaSetupRequired);
        fixture.Users.SupportsUserTwoFactor.Returns(true);
        fixture.Users.SupportsUserAuthenticatorKey.Returns(true);
        fixture.Users.GetTwoFactorEnabledAsync(fixture.User).Returns(false);

        if (verifyEnrollment)
        {
            fixture.Users.SupportsUserTwoFactorRecoveryCodes.Returns(false);
            fixture.Users.VerifyTwoFactorTokenAsync(fixture.User, fixture.Users.Options.Tokens.AuthenticatorTokenProvider, "123456").Returns(true);
            fixture.Users.SetTwoFactorEnabledAsync(fixture.User, true).Returns(IdentityResult.Success);
            var page = new EnableAuthenticator(fixture.Manager, CreateAuthorizationOptions(true), AuthenticationClaimConfig.Default)
            {
                QrCodeVerify = new QrCodeVerifyModel { Code = "123456" },
                PageContext = new PageContext { HttpContext = fixture.Http }
            };

            (await page.OnPostVerifyAsync()).Should().BeOfType<PageResult>();

            page.SetupCompleted.Should().BeTrue();
            fixture.Log.EventId.Should().Be(HostingLogEvents.IdentityFactorChanged.Id);
            fixture.Log.EventReason.Should().Be("authenticator_enabled");
            ((List<object>)fixture.Log.GetLogs()["AdditionalEvents"]).Should().Equal(
                new ScopeEvent(HostingLogEvents.IdentityRevocation, "forced", "enrollment_sign_out"));
        }
        else
        {
            fixture.Users.SupportsUserSecurityStamp.Returns(true);
            fixture.Users.GetSecurityStampAsync(fixture.User).Returns("rotated");
            fixture.AuthService.AuthenticateAsync(fixture.Http, IdentityConstants.ApplicationScheme).Returns(
                AuthenticateResult.Success(new AuthenticationTicket(fixture.Http.User, IdentityConstants.ApplicationScheme)));
            var page = new EnableAuthenticator(fixture.Manager, CreateAuthorizationOptions(true), AuthenticationClaimConfig.Default)
            {
                PageContext = new PageContext { HttpContext = fixture.Http }
            };

            (await page.OnPostStartAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Account/Login");

            fixture.Log.EventId.Should().Be(HostingLogEvents.IdentityRevocation.Id);
            fixture.Log.EventOutcome.Should().Be("forced");
            fixture.Log.EventReason.Should().Be("setup_session_sign_out");
            fixture.Log.GetLogs().Should().NotContainKey("AdditionalEvents");
        }

        fixture.AssertSingleRevocationAndSignedOut();
    }

    [Fact]
    public void EnableAuthenticator_Should_Initialize_Verification_Input()
    {
        var authenticator = new EnableAuthenticator(null!, CreateAuthorizationOptions(true), AuthenticationClaimConfig.Default);
        authenticator.QrCodeVerify.Should().NotBeNull();
    }

    private static UrlHelper CreateUrlHelper() => new(new ActionContext { RouteData = new() });

    private sealed class LoginModel(SignInManager<IdentityUser> manager, IOptions<AuthorizationOptions> authorization,
        TimeProvider clock, AuthenticationClaimConfig claims) : LoginPageModel<IdentityUser>(manager, authorization, clock, claims)
    {
        protected override string HomePageName => "/Dashboard";
        protected override string MfaSetupPageName => "/Account/SetupMfa";
        protected override string MfaChallengePageName => "/Account/VerifyMfa";
        protected override ApiEndpoint ConfirmationEndpoint { get; } =
            new(typeof(IdentityRegisterControllerBase<IdentityUser>), nameof(IdentityRegisterControllerBase<IdentityUser>.ConfirmEmail));
    }

    private sealed class EnableAuthenticator(SignInManager<IdentityUser> manager, IOptions<AuthorizationOptions> authorization,
        AuthenticationClaimConfig claims) : EnableAuthenticatorPageModel<IdentityUser>(manager, authorization, claims)
    {
        protected override string LoginPageName => "/Account/Login";
        protected override string LogoutPageName => "/Account/Logout";
    }
}
