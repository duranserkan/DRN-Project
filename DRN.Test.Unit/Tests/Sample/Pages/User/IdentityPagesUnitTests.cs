using System.Globalization;
using System.Text;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Scope;
using static DRN.Test.Unit.Tests.Framework.Hosting.Identity.IdentityUnitTestSupport;
using DRN.Test.Utils.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Sample.Application.Services.SampleIdentity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Controllers.User;
using Sample.Hosted.Helpers;
using Sample.Hosted.Identity;
using Sample.Hosted.Pages.System;
using Sample.Hosted.Pages.User;
using Sample.Hosted.Pages.User.Management;
using Sample.Hosted.Pages.User.Profile;
using Sample.Hosted.Settings;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using IdentitySignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace DRN.Test.Unit.Tests.Sample.Pages.User;

public class IdentityPagesUnitTests
{
    private const string RegistrationReceipt = "Check your inbox for account instructions. If you still need a confirmation link, you can request another.";
    private const string SetupReceipt = "If setup instructions are available for this address, follow the link in your email to continue.";

    [Theory]
    [DataInlineUnit(true, false, false, null, false)]
    [DataInlineUnit(true, true, false, null, false)]
    [DataInlineUnit(true, true, false, MfaClaimValues.MfaInProgress, false)]
    [DataInlineUnit(true, true, true, null, true)]
    [DataInlineUnit(false, true, false, MfaClaimValues.MfaSetupRequired, false)]
    [DataInlineUnit(false, true, false, null, true)]
    public void Login_OnGet_Should_Redirect_Only_When_Mfa_Policy_Is_Met(
        bool mfaEnforced, bool authenticated, bool mfaCompleted, string? mfaState, bool shouldRedirectHome)
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var model = new LoginModel(signInManager, CreateAuthorizationOptions(mfaEnforced), TimeProvider.System, AuthenticationClaimConfig.Default)
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { User = CreatePrincipal(authenticated, mfaCompleted, mfaState) } },
            Url = CreateUrlHelper()
        };

        var result = model.OnGet("/User/Profile/Details");

        if (shouldRedirectHome)
            result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/Home");
        else
        {
            result.Should().BeOfType<PageResult>();
            model.Input.ReturnUrl.Should().Be("/User/Profile/Details");
        }
    }

    [Fact]
    public async Task Login_OnPost_Should_Use_TUser_Overload_Single_Hash_And_5m_NonRefreshable_MfaInProgress_Cookie()
    {
        var now = new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero);
        var clock = new TestTimeProvider(now);
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var user = new SampleUser { Id = "u1", UserName = "renamed-account", Email = "user@example.com" };
        userManager.FindByEmailAsync("user@example.com").Returns(user);
        signInManager.CanSignInAsync(user).Returns(true);
        userManager.GetTwoFactorEnabledAsync(user).Returns(true);
        signInManager.PasswordSignInAsync(user, "Password!1", true, true).Returns(IdentitySignInResult.TwoFactorRequired);

        AuthenticationProperties? issuedProperties = null;
        signInManager.SignInAsync(user, Arg.Do<AuthenticationProperties>(props => issuedProperties = props), MfaClaimValues.MfaInProgress)
            .Returns(Task.CompletedTask);

        var model = new LoginModel(signInManager, CreateAuthorizationOptions(true), clock, AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = "user@example.com", Password = "Password!1", RememberMe = true, ReturnUrl = "/User/Profile/Details" },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() },
            Url = CreateUrlHelper()
        };

        var result = await model.OnPostAsync();

        var redirect = result.Should().BeOfType<RedirectToPageResult>().Which;
        redirect.PageName.Should().Be("/User/LoginWith2Fa");
        await signInManager.Received(1).PasswordSignInAsync(user, "Password!1", true, true);
        await signInManager.DidNotReceive().PasswordSignInAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>());
        await userManager.DidNotReceive().CheckPasswordAsync(Arg.Any<SampleUser>(), Arg.Any<string>());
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
        var user = new SampleUser { Id = "u1" };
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
        var user = new SampleUser();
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
        (await Login().OnPostAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/User/LoginWith2Fa");
    }

    [Fact]
    public async Task Phone_Only_Confirmation_Should_Not_Request_An_Email_Resend()
    {
        using var users = CreateUserManager();
        var manager = CreateSignInManager(users);
        manager.Options.SignIn.RequireConfirmedPhoneNumber = true;
        var user = new SampleUser();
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
        var user = new SampleUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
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
        await signInManager.DidNotReceive().PasswordSignInAsync(Arg.Any<SampleUser>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>());
        var recipients = new List<string>();
        queue.Requests.Complete();
        await queue.Requests.RunAsync((request, _) =>
        {
            request.Key.IsRecovery.Should().BeFalse();
            recipients.Add(request.Email);
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan);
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
        var user = new SampleUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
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
        var user = new SampleUser { Id = "u1", Email = email, UserName = email };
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
        var user = new SampleUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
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

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/User/Management/EnableAuthenticator");
        await signInManager.Received(1).CheckPasswordSignInAsync(user, "Password!1", true);
        await userManager.DidNotReceive().CheckPasswordAsync(Arg.Any<SampleUser>(), Arg.Any<string>());
        issuedProperties.Should().NotBeNull();
        issuedProperties!.AllowRefresh.Should().BeFalse();
        issuedProperties.IsPersistent.Should().BeFalse();
        issuedProperties.ExpiresUtc.Should().Be(now.AddMinutes(5));
    }

    [Theory]
    [DataInlineUnit(true, "/User/Profile/Details")]
    [DataInlineUnit(false, "/User/Profile/Details")]
    [DataInlineUnit(false, "https://example.org/")]
    public async Task Password_Only_Success_Should_Respect_The_Global_Policy(bool enforceMfa, string returnUrl)
    {
        using var users = CreateUserManager();
        var signIn = CreateSignInManager(users);
        const string email = "user@example.com";
        var user = new SampleUser { Email = email };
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
                result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.Root.Home);
        }
    }

    [Fact]
    public async Task Register_OnPost_Should_Queue_Confirmation_And_Redirect_To_Login()
    {
        using var users = CreateUserManager();
        var queue = new RegistrationEmailQueue();
        using var provider = new ServiceCollection().AddSingleton(queue).BuildServiceProvider();
        const string email = "newuser@example.com";
        var admins = Substitute.For<IUserAdminRepository>();
        admins.CreateRegistrationAsync(Arg.Any<SampleUser>()).Returns(IdentityResult.Success);
        users.GetEmailAsync(Arg.Any<SampleUser>()).Returns(email);
        var http = new DefaultHttpContext { RequestServices = provider };
        var initialAdmin = new InitialAdminRegistration(new IdentityConfig(), admins, users);
        var model = new RegisterModel(initialAdmin)
        {
            Input = new RegisterInput { Email = email },
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };

        var result = await model.OnPostAsync();

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Login);
        model.TempData[Get.TempDataKeys.StatusMessage].Should().Be(RegistrationReceipt);
        var recipients = new List<string>();
        queue.Requests.Complete();
        await queue.Requests.RunAsync((request, _) =>
        {
            recipients.Add(request.Email);
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan);
        recipients.Should().Equal(email);
    }

    [Fact]
    public async Task Register_OnPost_Should_Match_Status_Message_For_Reserved_Initial_Admin()
    {
        var identityOptions = new IdentityOptions();
        DrnIdentityDefaults.ApplyDefaults(identityOptions);
        using var users = CreateUserManager(identityOptions, new PasswordValidator<SampleUser>());
        const string email = "operator@example.test";
        var reservedUser = new SampleUser { Id = "admin-1", Email = email, UserName = email };
        var admins = Substitute.For<IUserAdminRepository>();
        admins.IsInitialSetupCompleteAsync().Returns(false);
        admins.GetOrCreateInitialUserAsync(email).Returns(reservedUser);
        users.GetEmailAsync(reservedUser).Returns(email);
        users.FindByEmailAsync(email).Returns(reservedUser);
        var confirmation = Substitute.For<IIdentityConfirmationService>();
        using var provider = new ServiceCollection().AddSingleton<RegistrationEmailQueue>().AddSingleton(users)
            .AddSingleton(confirmation).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        var initialAdmin = new InitialAdminRegistration(new IdentityConfig { InitialSystemAdminEmail = email }, admins, users);
        var model = new RegisterModel(initialAdmin)
        {
            Input = new RegisterInput { Email = email },
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };

        var validResult = await model.OnPostAsync();

        validResult.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Login);
        model.TempData[Get.TempDataKeys.StatusMessage].Should().Be(RegistrationReceipt);
        await admins.Received(1).GetOrCreateInitialUserAsync(email);
        await admins.DidNotReceiveWithAnyArgs().CreateRegistrationAsync(default!);
        await confirmation.DidNotReceiveWithAnyArgs().SendConfirmationEmailAsync<SampleUser>(default!, default!, default!, default!, default!);
        var requests = provider.GetRequiredService<RegistrationEmailQueue>().Requests;
        requests.Complete();
        await requests.RunAsync((request, _) => request.DeliverAsync(http), Timeout.InfiniteTimeSpan);
        await confirmation.Received(1).SendConfirmationEmailAsync(reservedUser, users, http,
            Get.Endpoint.User.Identity.RegisterController.ConfirmEmail, email);
    }

    [Theory]
    [DataInlineUnit("", "operator@example.test", false, false, null)]
    [DataInlineUnit("operator@example.test", "operator@example.test", true, false, "operator@example.test")]
    [DataInlineUnit("other@example.test", "operator@example.test", false, true, null)]
    [DataInlineUnit("  Operator@example.test  ", "  operator@example.test  ", false, true, "Operator@example.test")]
    public async Task Setup_Should_Acknowledge_All_Addresses_And_Look_Up_Only_The_Configured_Match(
        string configuredEmail, string submittedEmail, bool completed, bool formOpen, string? expectedLookup)
    {
        using var users = CreateUserManager();
        var admins = Substitute.For<IUserAdminRepository>();
        admins.IsInitialSetupCompleteAsync().Returns(completed);
        var initialAdmin = new InitialAdminRegistration(new IdentityConfig { InitialSystemAdminEmail = configuredEmail }, admins, users);
        using var provider = new ServiceCollection().AddSingleton<RegistrationEmailQueue>().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        var model = new SetupModel(initialAdmin)
        {
            Email = submittedEmail,
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };

        if (formOpen)
            (await model.OnGetAsync()).Should().BeOfType<PageResult>();
        else
            (await model.OnGetAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.Root.Home);
        (await model.OnPostAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Login);
        model.TempData[Get.TempDataKeys.StatusMessage].Should().Be(SetupReceipt);
        if (expectedLookup == null)
            await admins.DidNotReceiveWithAnyArgs().GetOrCreateInitialUserAsync(default!);
        else
            await admins.Received(1).GetOrCreateInitialUserAsync(expectedLookup);
        await admins.DidNotReceiveWithAnyArgs().CreateRegistrationAsync(default!);
        await admins.DidNotReceiveWithAnyArgs().GrantInitialSystemAdminAsync(default!);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Setup_Should_Keep_The_Queue_Suppression_Reason_Without_Reporting_Failure(bool confirmed)
    {
        const string email = "operator@example.test";
        using var users = CreateUserManager();
        var user = new SampleUser { Email = email };
        var admins = Substitute.For<IUserAdminRepository>();
        admins.GetOrCreateInitialUserAsync(email).Returns(user);
        users.GetEmailAsync(user).Returns(email);
        users.IsEmailConfirmedAsync(user).Returns(confirmed);
        var initialAdmin = new InitialAdminRegistration(new IdentityConfig { InitialSystemAdminEmail = email }, admins, users);
        var queue = new RegistrationEmailQueue();
        using var provider = new ServiceCollection().AddSingleton(queue).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        http.Features.Set<IScopedLog>(log);
        queue.MarkDelivered(new RegistrationEmailKey(typeof(SampleUser), http.Request.Host, http.Request.PathBase.Value,
            string.Empty, email.ToUpperInvariant(), confirmed));

        var model = new SetupModel(initialAdmin)
        {
            Email = email,
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };

        (await model.OnPostAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Login);
        model.TempData[Get.TempDataKeys.StatusMessage].Should().Be(SetupReceipt);

        var logs = log.GetLogs();
        logs["IdentityMailSuppressionReason"].Should().Be("RecipientCooldown");
        logs.Should().NotContainKey("RegistrationFailure");
        log.HasWarning.Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Instruction_Failures_Should_Preserve_The_Acknowledgement_And_Record_Safe_Diagnostics(bool storeFailure)
    {
        const string email = "operator@example.test";
        using var users = CreateUserManager();
        var admins = Substitute.For<IUserAdminRepository>();
        var config = new IdentityConfig { InitialSystemAdminEmail = storeFailure ? email : null };
        var initialAdmin = new InitialAdminRegistration(config, admins, users);
        var queue = new RegistrationEmailQueue();
        using var provider = new ServiceCollection().AddSingleton(queue).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        http.Features.Set<IScopedLog>(log);
        var pageContext = new PageContext { HttpContext = http };
        var tempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>());
        IActionResult result;
        if (storeFailure)
        {
            admins.GetOrCreateInitialUserAsync(email).Returns(Task.FromException<SampleUser?>(new InvalidOperationException(email)));
            var model = new SetupModel(initialAdmin) { Email = email, PageContext = pageContext, TempData = tempData };
            result = await model.OnPostAsync();
        }
        else
        {
            admins.CreateRegistrationAsync(Arg.Any<SampleUser>()).Returns(_ =>
            {
                // The worker stops after admission and the account write can no longer be undone.
                queue.Requests.Complete();
                return IdentityResult.Success;
            });
            users.GetEmailAsync(Arg.Any<SampleUser>()).Returns(email);
            var model = new RegisterModel(initialAdmin)
            {
                Input = new RegisterInput { Email = email },
                PageContext = pageContext,
                TempData = tempData
            };
            result = await model.OnPostAsync();
        }

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Login);
        tempData[Get.TempDataKeys.StatusMessage].Should().Be(storeFailure ? SetupReceipt : RegistrationReceipt);
        var logs = log.GetLogs();
        logs["RegistrationStage"].Should().Be(storeFailure ? "AccountStore" : "QueueAdmission");
        logs["RegistrationFailure"].Should().Be(storeFailure ? "AccountAccessFailed" : "AdmissionRejected");
        logs.Should().NotContainKey("SmtpDeliveryStage");
        System.Text.Json.JsonSerializer.Serialize(logs).Should().NotContain(email);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Register_Page_And_Api_Should_Return_503_Before_Creating_User_When_Queue_Is_Closed_Or_Full(
        DrnTestContextUnit services, bool closed)
    {
        using var users = CreateUserManager();
        var queue = new RegistrationEmailQueue();
        var endpoint = Get.Endpoint.User.Identity.RegisterController.ConfirmEmail;
        var fillContext = new DefaultHttpContext();
        if (closed) queue.Requests.Complete();
        var capacity = queue.Requests.AvailableSlots;
        for (var i = 1; !closed && i <= capacity; i++)
        {
            fillContext.Connection.RemoteIpAddress = System.Net.IPAddress.Parse($"198.51.100.{i}");
            queue.TryEnqueue<SampleUser>(fillContext, $"queued-{i}@example.test", endpoint).Should().BeTrue();
        }
        var admins = Substitute.For<IUserAdminRepository>();
        services.ServiceCollection.AddSingleton(queue);
        services.ServiceCollection.AddSingleton(CreateSignInManager(users));
        ScopeContext.InitializeForTest(services);

        var initialAdmin = new InitialAdminRegistration(new IdentityConfig(), admins, users);
        var pageHttp = new DefaultHttpContext { RequestServices = services };
        var registerPage = new RegisterModel(initialAdmin)
        {
            Input = new RegisterInput { Email = "blocked@example.test" },
            PageContext = new PageContext { HttpContext = pageHttp },
            TempData = new TempDataDictionary(pageHttp, Substitute.For<ITempDataProvider>())
        };

        var pageResult = await registerPage.OnPostAsync();

        pageResult.Should().BeOfType<PageResult>();
        registerPage.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        registerPage.ModelState[string.Empty]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Contain("temporarily unavailable");
        await admins.DidNotReceiveWithAnyArgs().CreateRegistrationAsync(default!);

        var controller = new SampleIdentityRegisterController(initialAdmin)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };
        var apiResult = await controller.Register(new() { Email = "blocked@example.test" });
        apiResult.Should().BeOfType<StatusCodeHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        await admins.DidNotReceiveWithAnyArgs().CreateRegistrationAsync(default!);
    }

    [Fact]
    public async Task Confirmation_Should_Deliver_Password_Setup_Independently_Of_The_Client_Connection()
    {
        using var users = CreateUserManager();
        var admins = Substitute.For<IUserAdminRepository>();
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var user = new SampleUser { Id = "u-confirm", Email = "user@example.test" };
        users.FindByIdAsync(user.Id).Returns(user);
        users.IsEmailConfirmedAsync(user).Returns(false, true);
        users.GetEmailAsync(user).Returns("user@example.test");
        users.GeneratePasswordResetTokenAsync(user).Returns("reset-token");
        admins.ConfirmRegistrationAsync(user, "valid-code", Arg.Any<CancellationToken>()).Returns(IdentityResult.Success);
        using var cts = new CancellationTokenSource();
        users.FindByEmailAsync("user@example.test").Returns(user);
        var queue = new RegistrationEmailQueue();
        await using var services = new ServiceCollection()
            .AddSingleton(CreateSignInManager(users))
            .AddSingleton(queue)
            .AddSingleton(users)
            .AddSingleton(sender)
            .BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services, RequestAborted = cts.Token };
        var controller = new SampleIdentityRegisterController(new InitialAdminRegistration(new IdentityConfig(), admins, users))
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };

        var result = await controller.ApplyConfirmation(user.Id, WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes("valid-code")), null);

        result.Should().BeOfType<ContentHttpResult>().Which.ResponseContent.Should().Be("Thank you for confirming your email.");
        await sender.DidNotReceiveWithAnyArgs().SendPasswordResetCodeAsync(default!, default!, default!);
        await cts.CancelAsync();
        queue.Requests.Complete();
        var worker = new DefaultHttpContext { RequestServices = services };
        await queue.Requests.RunAsync((request, _) => request.DeliverAsync(worker), Timeout.InfiniteTimeSpan);
        await sender.Received(1).SendPasswordResetCodeAsync(user, "user@example.test", Arg.Any<string>());
        await admins.Received(1).ConfirmRegistrationAsync(user, "valid-code", Arg.Any<CancellationToken>());
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Provisioning_Should_Publish_The_Replacement_Cookie_And_Audit_Only_After_Commit(bool failCommit)
    {
        var store = Substitute.For<IIdentityAttemptStore<SampleUser>>();
        using var users = CreateUserManagerWithStore(store);
        var manager = CreateSignInManager(users);
        var user = new SampleUser { Id = "user-1" };
        var original = CreatePrincipal(true, false, MfaClaimValues.MfaSetupRequired);
        var replacement = CreatePrincipal(true, false, null);
        var properties = new AuthenticationProperties { AllowRefresh = false, ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) };
        var ticket = new AuthenticationTicket(original, properties, IdentityConstants.ApplicationScheme);
        var authentication = Substitute.For<IAuthenticationService>();
        using var services = new ServiceCollection().AddSingleton(authentication).AddSingleton(AuthenticationClaimConfig.Default)
            .AddSingleton<IUserStore<SampleUser>>(store).BuildServiceProvider();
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
        var user = new SampleUser { Id = "user-1" };
        var principal = CreatePrincipal(true, false, MfaClaimValues.MfaSetupRequired);
        var options = new IdentityOptions();
        ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(options.ClaimsIdentity.SecurityStampClaimType, "issued"));
        var authentication = Substitute.For<IAuthenticationService>();
        using var services = new ServiceCollection().AddSingleton(authentication).AddSingleton<IUserStore<SampleUser>>(store)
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
        var factory = Substitute.For<IUserClaimsPrincipalFactory<SampleUser>>();
        ClaimsPrincipal Account(string id, string issuer = ClaimsIdentity.DefaultIssuer) => new(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, id, ClaimValueTypes.String, issuer)], ticket.AuthenticationScheme));
        var candidate = scenario switch
        {
            "different-user" => Account("other"),
            "different-issuer" => Account(user.Id, "other"),
            _ => Account(user.Id)
        };
        factory.CreateAsync(user).Returns(candidate, Account("other"));
        var manager = new DrnSignInManager<SampleUser>(users, Substitute.For<IHttpContextAccessor>(), factory,
            Options.Create(options), Substitute.For<ILogger<DrnSignInManager<SampleUser>>>(),
            Substitute.For<IAuthenticationSchemeProvider>(), Substitute.For<IUserConfirmation<SampleUser>>(),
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

        var result = await page.OnGetAsync();

        await users.Received(1).GetSecurityStampAsync(user);
        await authentication.DidNotReceiveWithAnyArgs().SignInAsync(default!, default, default!, default);
        if (scenario is "store-failure" or "store-exception")
        {
            result.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
            await authentication.DidNotReceiveWithAnyArgs().SignOutAsync(default!, default, default);
            await users.Received(1).ResetAuthenticatorKeyAsync(user);
            return;
        }

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/User/Login");
        await authentication.Received(1).SignOutAsync(http, ticket.AuthenticationScheme, null);
        await users.Received(scenario == "different-user-after-reset" ? 1 : 0).ResetAuthenticatorKeyAsync(user);
    }

    [Fact]
    public void Mfa_Pages_Should_Inherit_The_Restricted_Identity_Policies()
    {
        var enrollment = typeof(EnableAuthenticator).GetCustomAttribute<AuthorizeAttribute>();
        var challenge = typeof(LoginWith2Fa).GetCustomAttribute<AuthorizeAttribute>();

        (enrollment?.Policy).Should().Be(IdentityMfaPolicy.BrowserEnrollment);
        (challenge?.Policy).Should().Be(IdentityMfaPolicy.Challenge);
    }

    [Theory]
    [DataInlineUnit(typeof(LoginModel), nameof(LoginModel.Input))]
    [DataInlineUnit(typeof(RegisterModel), nameof(RegisterModel.Input))]
    [DataInlineUnit(typeof(ForgotPasswordModel), nameof(ForgotPasswordModel.Email))]
    [DataInlineUnit(typeof(ResetPasswordModel), nameof(ResetPasswordModel.Input))]
    [DataInlineUnit(typeof(ResendConfirmationEmailModel), nameof(ResendConfirmationEmailModel.Email))]
    [DataInlineUnit(typeof(SetupModel), nameof(SetupModel.Email))]
    [DataInlineUnit(typeof(EnableAuthenticator), nameof(EnableAuthenticator.QrCodeVerify))]
    [DataInlineUnit(typeof(LoginWith2Fa), nameof(LoginWith2Fa.Login2FaModel))]
    [DataInlineUnit(typeof(ProfileEditModel), nameof(ProfileEditModel.Input))]
    public void Account_Pages_Should_Require_Form_Input(Type page, string property) =>
        page.GetProperty(property)!.GetCustomAttribute<FromFormAttribute>().Should().NotBeNull();

    [Theory]
    [DataInlineUnit(typeof(LoginModel))]
    [DataInlineUnit(typeof(EnableAuthenticator))]
    [DataInlineUnit(typeof(LoginWith2Fa))]
    public void Mfa_Pages_Should_Disable_Response_Caching(Type page)
    {
        var responseCache = page.GetCustomAttribute<ResponseCacheAttribute>();

        responseCache.Should().NotBeNull();
        responseCache!.Duration.Should().Be(0);
        responseCache.Location.Should().Be(ResponseCacheLocation.None);
        responseCache.NoStore.Should().BeTrue();
    }

    [Fact]
    public async Task Logout_OnPost_Should_Clear_InvalidCodeAttempts_Cookie_And_Sign_Out()
    {
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var context = new DefaultHttpContext
        {
            User = CreatePrincipal(authenticated: true, mfaCompleted: true, mfaState: null)
        };
        var model = new LogoutModel(signInManager) { PageContext = new PageContext { HttpContext = context } };

        var result = await model.OnPostAsync();

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/HomeAnonymous");
        await signInManager.Received(1).SignOutAsync();
        context.Response.Headers.SetCookie.ToString().Should().Contain("InvalidCodeAttempts=;");
    }

    [Theory]
    [DataInlineUnit]
    public async Task Profile_Edit_Should_Show_A_Rejected_Phone_Change_Without_Changing_The_Session(DrnTestContextUnit services)
    {
        services.ServiceCollection.AddLogging().AddMvcCore().AddDataAnnotations();
        using var users = CreateUserManager();
        var signIn = CreateSignInManager(users);
        signIn.Options.SignIn.RequireConfirmedPhoneNumber = true;
        var service = Substitute.For<IUserProfileService>();
        var http = new DefaultHttpContext { User = CreatePrincipal(true, true, null), RequestServices = services };
        var page = new TestProfileEditModel(service, signIn)
        {
            PageContext = new PageContext { HttpContext = http }
        };
        await page.BindProfileAsync("true", "");
        var user = new SampleUser { PhoneNumber = "+15551234567", PhoneNumberConfirmed = true };
        var error = new IdentityError { Code = "PhoneChangeRequiresVerification", Description = "A confirmed number is required." };
        service.UpdateUserAsync(page.Input, http.User).Returns(new UserProfileEditResult(IdentityResult.Failed(error), user));

        (await page.OnPostAsync()).Should().BeOfType<PageResult>();

        page.ModelState[string.Empty]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(error.Description);
        await signIn.DidNotReceive().SignOutAsync();
        await signIn.DidNotReceive().RefreshSignInAsync(Arg.Any<SampleUser>());
    }

    [Theory]
    [DataInlineUnit("true", null, "+15551234567", "+15551234567")]
    [DataInlineUnit("false", "+15557654321", "", null)]
    [DataInlineUnit("true", null, "", null)]
    [DataInlineUnit("false", "+15557654321", null, "+15557654321")]
    [DataInlineUnit("true", "+15557654321", "+15557654321", "+15557654321")]
    [DataInlineUnit(null, null, "+15551234567", "+15551234567")]
    public async Task Profile_Edit_Should_Require_Slim_UI_And_Sign_Out_Only_When_The_Phone_Changes(
        DrnTestContextUnit services, string? slimUi, string? currentPhone, string? phone, string? expectedPhone)
    {
        services.ServiceCollection.AddLogging().AddMvcCore().AddDataAnnotations();
        using var users = CreateUserManager();
        var signIn = CreateSignInManager(users);
        var service = Substitute.For<IUserProfileService>();
        var http = new DefaultHttpContext { User = CreatePrincipal(true, true, null), RequestServices = services };
        var user = new SampleUser { Id = "user-1" };
        users.GetUserIdAsync(user).Returns(user.Id);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        http.Features.Set<IScopedLog>(log);
        var model = new TestProfileEditModel(service, signIn)
        {
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };
        await model.BindProfileAsync(slimUi, phone);
        model.Input.ToUserProfileModel(currentPhone).PhoneNumber.Should().Be(expectedPhone);
        var changePhone = currentPhone != expectedPhone;
        service.UpdateUserAsync(model.Input, http.User).Returns(
            new UserProfileEditResult(IdentityResult.Success, user) { RequiresNewSignIn = changePhone });

        var result = await model.OnPostAsync();

        if (slimUi == null)
        {
            result.Should().BeOfType<BadRequestObjectResult>();
            await service.DidNotReceive().UpdateUserAsync(Arg.Any<UserProfileEditModel>(), http.User);
            await signIn.DidNotReceive().SignOutAsync();
            await signIn.DidNotReceive().RefreshSignInAsync(user);
            return;
        }

        model.Input.SlimUI.Should().Be(bool.Parse(slimUi));
        var redirect = result.Should().BeOfType<RedirectToPageResult>().Which;
        if (changePhone)
        {
            redirect.PageName.Should().Be(Get.Page.User.Login);
            await signIn.Received(1).SignOutAsync();
            await signIn.DidNotReceive().RefreshSignInAsync(user);
            model.TempData[Get.TempDataKeys.StatusMessage].Should().BeOfType<string>().Which.Should().Contain("Sign in again");
            log.EventReason.Should().Be("phone_number_changed");
        }
        else
        {
            redirect.PageName.Should().Be(Get.Page.User.Profile.Details);
            await signIn.DidNotReceive().SignOutAsync();
            await signIn.Received(1).RefreshSignInAsync(user);
        }
    }

    [Theory]
    [DataInlineUnit(0.5, 1, "1 minute")]
    [DataInlineUnit(1.0, 1, "1 minute")]
    [DataInlineUnit(5.0, 5, "5 minutes")]
    public void Lockout_OnGet_Should_Read_IdentityOptions_And_Format_Singular_Or_Plural_Duration(
        double configuredMinutes, int expectedMinutes, string expectedText)
    {
        var options = Options.Create(new IdentityOptions
        {
            Lockout = new LockoutOptions { DefaultLockoutTimeSpan = TimeSpan.FromMinutes(configuredMinutes) }
        });
        var model = new LockoutModel(options);

        model.OnGet();

        model.LockoutMinutes.Should().Be(expectedMinutes);
        model.LockoutDurationText.Should().Be(expectedText);
    }

    [Fact]
    public void Sample_Identity_PageModels_Should_Initialize_Bound_Inputs_NonNull()
    {
        var register = new RegisterModel(null!);
        var authenticator = new EnableAuthenticator(null!, CreateAuthorizationOptions(true), AuthenticationClaimConfig.Default);
        var profileEdit = new ProfileEditModel(Substitute.For<IUserProfileService>(), null!);
        var profilePicture = new ProfilePictureModel(Substitute.For<IProfilePictureService>(), null!, null!);

        register.Input.Should().NotBeNull();
        authenticator.QrCodeVerify.Should().NotBeNull();
        profileEdit.Input.Should().NotBeNull();
        profilePicture.Input.Should().NotBeNull();
    }

    [Theory]
    [DataInlineUnit("unknown-account", 1)]
    [DataInlineUnit("disallowed-locked-out", 1)]
    [DataInlineUnit("disallowed-passwordless", 1)]
    [DataInlineUnit("disallowed-with-password", 0)]
    public async Task Login_OnPost_Should_Run_Dummy_Hash_For_Unknown_LockedOut_And_Passwordless_Unconfirmed_Accounts(
        DrnTestContextUnit services, string scenario, int expectedDummyHashes)
    {
        var hasher = Substitute.For<IPasswordHasher<SampleUser>>();
        hasher.HashPassword(Arg.Any<SampleUser>(), Arg.Any<string>()).Returns("dummy-hash");
        var store = Substitute.For<IUserPasswordStore<SampleUser>, IUserLockoutStore<SampleUser>>();
        using var userManager = CreateUserManagerWithStore(store);
        var signInManager = CreateSignInManager(userManager);
        services.ServiceCollection.AddSingleton(hasher);
        ScopeContext.InitializeForTest(services);

        var user = new SampleUser { Id = "u1", Email = "user@example.com", UserName = "user@example.com" };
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
        hasher.Received(expectedDummyHashes).HashPassword(Arg.Any<SampleUser>(), Arg.Any<string>());
    }

    private sealed class TestProfileEditModel(IUserProfileService service, SignInManager<SampleUser> signInManager)
        : ProfileEditModel(service, signInManager)
    {
        public async Task BindProfileAsync(string? slimUi, string? phone)
        {
            var fields = new Dictionary<string, StringValues>();
            if (phone != null) fields["Input.PhoneNumber"] = phone;
            if (slimUi != null) fields["Input.SlimUI"] = slimUi;
            var form = new FormValueProvider(BindingSource.Form, new FormCollection(fields), CultureInfo.InvariantCulture);
            (await TryUpdateModelAsync(Input, nameof(Input), form)).Should().BeTrue();
        }
    }

    [Theory]
    [DataInlineUnit]
    public async Task ProfileEdit_Forced_SignOut_With_DrnSignInManager_Should_Emit_Single_IdentityRevocation_Event(DrnTestContextUnit services)
    {
        services.ServiceCollection.AddLogging().AddMvcCore().AddDataAnnotations();
        using var fixture = CreateForcedSignOutFixture(services, mfaCompleted: true, mfaState: null);
        var profileService = Substitute.For<IUserProfileService>();
        profileService.UpdateUserAsync(Arg.Any<UserProfileEditModel>(), fixture.Http.User).Returns(
            new UserProfileEditResult(IdentityResult.Success, fixture.User) { RequiresNewSignIn = true });
        var page = new TestProfileEditModel(profileService, fixture.Manager)
        {
            PageContext = new PageContext { HttpContext = fixture.Http },
            TempData = new TempDataDictionary(fixture.Http, Substitute.For<ITempDataProvider>())
        };
        await page.BindProfileAsync("false", "+15551234567");

        (await page.OnPostAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Login);

        fixture.Log.EventId.Should().Be(HostingLogEvents.IdentityRevocation.Id);
        fixture.Log.EventOutcome.Should().Be("forced");
        fixture.Log.EventReason.Should().Be("phone_number_changed");
        fixture.Log.GetLogs().Should().NotContainKey("AdditionalEvents");
        fixture.AssertSingleRevocationAndSignedOut();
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

            (await page.OnGetAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/User/Login");

            fixture.Log.EventId.Should().Be(HostingLogEvents.IdentityRevocation.Id);
            fixture.Log.EventOutcome.Should().Be("forced");
            fixture.Log.EventReason.Should().Be("setup_session_sign_out");
            fixture.Log.GetLogs().Should().NotContainKey("AdditionalEvents");
        }

        fixture.AssertSingleRevocationAndSignedOut();
    }

    private static ForcedSignOutFixture CreateForcedSignOutFixture(DrnTestContextUnit services, bool mfaCompleted, string? mfaState)
    {
        var store = Substitute.For<IIdentityAttemptStore<SampleUser>, IUserSecurityStampStore<SampleUser>>();
        var users = CreateUserManagerWithStore(store);
        ConfigureFactorAttempts(users);
        var user = new SampleUser { Id = "user-1", Email = "user@example.com", UserName = "user@example.com" };
        var authService = Substitute.For<IAuthenticationService>();
        var logger = Substitute.For<ILogger<DrnSignInManager<SampleUser>>>();
        logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        var options = new IdentityOptions();
        options.Tokens.ProviderMap[options.Tokens.AuthenticatorTokenProvider] =
            new TokenProviderDescriptor(typeof(DrnAuthenticatorTokenProvider<SampleUser>));
        users.Options.Tokens.ProviderMap[users.Options.Tokens.AuthenticatorTokenProvider] =
            new TokenProviderDescriptor(typeof(DrnAuthenticatorTokenProvider<SampleUser>));
        var principal = CreatePrincipal(authenticated: true, mfaCompleted: mfaCompleted, mfaState: mfaState);
        ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(options.ClaimsIdentity.SecurityStampClaimType, "issued"));
        services.ServiceCollection.AddSingleton(authService).AddSingleton<IUserStore<SampleUser>>(store)
            .AddSingleton(AuthenticationClaimConfig.Default);
        var http = new DefaultHttpContext { RequestServices = services, User = principal };
        var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        http.Features.Set<IScopedLog>(log);
        var manager = CreateTestDrnSignInManager(users, http, logger, options);
        users.GetUserAsync(principal).Returns(user);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.GetUserId(Arg.Any<ClaimsPrincipal>()).Returns(user.Id);
        users.IsLockedOutAsync(user).Returns(false);
        return new ForcedSignOutFixture(users, manager, authService, logger, settings, log, http, user);
    }

    private sealed class ForcedSignOutFixture(
        UserManager<SampleUser> users,
        TestDrnSignInManager manager,
        IAuthenticationService authService,
        ILogger<DrnSignInManager<SampleUser>> logger,
        AppSettings settings,
        ScopedLog log,
        DefaultHttpContext http,
        SampleUser user) : IDisposable
    {
        internal UserManager<SampleUser> Users { get; } = users;
        internal TestDrnSignInManager Manager { get; } = manager;
        internal IAuthenticationService AuthService { get; } = authService;
        internal ScopedLog Log { get; } = log;
        internal DefaultHttpContext Http { get; } = http;
        internal SampleUser User { get; } = user;

        internal void AssertSingleRevocationAndSignedOut()
        {
            Http.User.Identity!.IsAuthenticated.Should().BeFalse();
            CountLoggedEvents(logger, HostingLogEvents.IdentityRevocation).Should().Be(1);
        }

        public void Dispose()
        {
            Users.Dispose();
            settings.Dispose();
        }
    }

    private static IOptions<AuthorizationOptions> CreateAuthorizationOptions(bool mfaEnforced) => Options.Create(new AuthorizationOptions
    {
        DefaultPolicy = mfaEnforced
            ? new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
            : new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()
    });

    private static ClaimsPrincipal CreatePrincipal(bool authenticated, bool mfaCompleted, string? mfaState)
    {
        if (!authenticated)
            return new ClaimsPrincipal(new ClaimsIdentity());

        List<Claim> claims = [new Claim(ClaimTypes.NameIdentifier, "user-1")];
        if (mfaCompleted)
            claims.Add(new Claim(AuthClaimTypes.AuthenticationMethods, MfaClaimValues.Amr));
        if (mfaState != null)
            claims.Add(new Claim(ClaimTypes.AuthenticationMethod, mfaState));

        return new ClaimsPrincipal(new ClaimsIdentity(claims, IdentityConstants.ApplicationScheme));
    }

    private static UrlHelper CreateUrlHelper() => new(new ActionContext { RouteData = new() });

}
