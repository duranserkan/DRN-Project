using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sample.Application.Services.SampleIdentity;
using Sample.Domain.SampleIdentity.Users;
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
    private const string SetupReceipt = "If setup instructions are available for this address, check your inbox. Enter any emailed reset code under Forgot password.";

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
        var model = new LoginModel(signInManager, userManager, CreateAuthorizationOptions(mfaEnforced), TimeProvider.System, AuthenticationClaimConfig.Default)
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
        var clock = new FixedTimeProvider(now);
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

        var model = new LoginModel(signInManager, userManager, CreateAuthorizationOptions(true), clock, AuthenticationClaimConfig.Default)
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
    [DataInlineUnit(false, IdentityEmailAdmission.Acknowledged, "stored@example.com", "Invalid login attempt.")]
    [DataInlineUnit(true, IdentityEmailAdmission.Acknowledged, "stored@example.com", "Confirmation is required to log in. Please confirm your email.")]
    [DataInlineUnit(true, IdentityEmailAdmission.QueueUnavailable, "stored@example.com", "We couldn't queue the confirmation email. Try signing in again later.")]
    [DataInlineUnit(true, IdentityEmailAdmission.InvalidEmail, null, "We couldn't send a confirmation email for this account.")]
    [DataInlineUnit(true, IdentityEmailAdmission.InvalidEmail, "invalid", "We couldn't send a confirmation email for this account.")]
    public async Task Login_OnPost_When_CanSignIn_Is_False_Should_Check_Password_Once_Before_Confirmation_Errors(
        DrnTestContextUnit services, bool passwordValid, IdentityEmailAdmission admission, string? storedEmail, string expectedMessage)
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
        var model = new LoginModel(signInManager, userManager, CreateAuthorizationOptions(true), TimeProvider.System, AuthenticationClaimConfig.Default)
        {
            Input = new LoginInput { Email = "user@example.com", Password = "Password!1" },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = await model.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        model.ModelState[string.Empty]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(expectedMessage);
        await userManager.Received(1).CheckPasswordAsync(user, "Password!1");
        await signInManager.DidNotReceive().PasswordSignInAsync(Arg.Any<SampleUser>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>());
        model.Response.StatusCode.Should().Be(queueUnavailable ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status200OK);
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

    [Fact]
    public async Task Login_OnPost_Without_TwoFactor_Should_Check_Password_Once_And_Issue_5m_NonRefreshable_Setup_Cookie()
    {
        var now = new DateTimeOffset(2026, 12, 4, 17, 5, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(now);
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

        var model = new LoginModel(signInManager, userManager, CreateAuthorizationOptions(true), clock, AuthenticationClaimConfig.Default)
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
        var page = new LoginModel(signIn, users, CreateAuthorizationOptions(enforceMfa), TimeProvider.System,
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
        admins.CreateRegistrationAsync(Arg.Any<SampleUser>(), "Password!1").Returns(IdentityResult.Success);
        users.GetEmailAsync(Arg.Any<SampleUser>()).Returns(email);
        var http = new DefaultHttpContext { RequestServices = provider };
        var initialAdmin = new InitialAdminRegistration(new IdentityConfig(), admins, users,
            Substitute.For<IEmailSender<SampleUser>>());
        var model = new RegisterModel(initialAdmin)
        {
            Input = new RegisterInput { Email = email, Password = "Password!1", ConfirmPassword = "Password!1" },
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
    public async Task Register_OnPost_Should_Validate_Password_And_Match_Status_Message_For_Reserved_Initial_Admin()
    {
        var identityOptions = new IdentityOptions();
        IdentitySettings.ApplyDefaults(identityOptions);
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
        var initialAdmin = new InitialAdminRegistration(new IdentityConfig { InitialSystemAdminEmail = email }, admins, users,
            Substitute.For<IEmailSender<SampleUser>>());
        var model = new RegisterModel(initialAdmin)
        {
            Input = new RegisterInput { Email = email, Password = "aaaaaaaa", ConfirmPassword = "aaaaaaaa" },
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };

        var weakResult = await model.OnPostAsync();

        weakResult.Should().BeOfType<PageResult>();
        model.ModelState.IsValid.Should().BeFalse();
        await admins.DidNotReceiveWithAnyArgs().GetOrCreateInitialUserAsync(default!);

        model.ModelState.Clear();
        model.Input = new RegisterInput { Email = email, Password = "Password!1", ConfirmPassword = "Password!1" };
        var validResult = await model.OnPostAsync();

        validResult.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Login);
        model.TempData[Get.TempDataKeys.StatusMessage].Should().Be(RegistrationReceipt);
        await admins.Received(1).GetOrCreateInitialUserAsync(email);
        await admins.DidNotReceiveWithAnyArgs().CreateRegistrationAsync(default!, default!);
        await confirmation.DidNotReceiveWithAnyArgs().SendConfirmationEmailAsync<SampleUser>(default!, default!, default!, default!, default!);
        var requests = provider.GetRequiredService<RegistrationEmailQueue>().Requests;
        requests.Complete();
        await requests.RunAsync((request, _) => request.DeliverAsync(http), Timeout.InfiniteTimeSpan);
        await confirmation.Received(1).SendConfirmationEmailAsync(reservedUser, users, http,
            Get.Endpoint.User.Identity.RegisterController.ConfirmEmail, email);
    }

    [Theory]
    [DataInlineUnit("", false, false)]
    [DataInlineUnit("operator@example.test", true, false)]
    [DataInlineUnit("other@example.test", false, true)]
    public async Task Setup_Should_Acknowledge_Even_An_Unconfigured_Address_Or_Completed_Setup(
        string configuredEmail, bool completed, bool formOpen)
    {
        using var users = CreateUserManager();
        var admins = Substitute.For<IUserAdminRepository>();
        admins.IsInitialSetupCompleteAsync().Returns(completed);
        var initialAdmin = new InitialAdminRegistration(new IdentityConfig { InitialSystemAdminEmail = configuredEmail }, admins,
            users, Substitute.For<IEmailSender<SampleUser>>());
        var http = new DefaultHttpContext();
        var model = new SetupModel(initialAdmin)
        {
            Email = "operator@example.test",
            PageContext = new PageContext { HttpContext = http },
            TempData = new TempDataDictionary(http, Substitute.For<ITempDataProvider>())
        };

        if (formOpen)
            (await model.OnGetAsync()).Should().BeOfType<PageResult>();
        else
            (await model.OnGetAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.Root.Home);
        (await model.OnPostAsync()).Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Login);
        model.TempData[Get.TempDataKeys.StatusMessage].Should().Be(SetupReceipt);
        await admins.Received(completed ? 1 : 0).GetOrCreateInitialUserAsync("operator@example.test");
        await admins.DidNotReceiveWithAnyArgs().CreateRegistrationAsync(default!, default!);
        await admins.DidNotReceiveWithAnyArgs().GrantInitialSystemAdminAsync(default!);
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
        var initialAdmin = new InitialAdminRegistration(config, admins, users, Substitute.For<IEmailSender<SampleUser>>());
        var queue = new RegistrationEmailQueue();
        queue.Requests.Complete();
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
            admins.CreateRegistrationAsync(Arg.Any<SampleUser>(), Arg.Any<string>()).Returns(IdentityResult.Success);
            users.GetEmailAsync(Arg.Any<SampleUser>()).Returns(email);
            var model = new RegisterModel(initialAdmin)
            {
                Input = new RegisterInput { Email = email, Password = "Password!1", ConfirmPassword = "Password!1" },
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

    [Fact]
    public async Task Logout_OnPost_Should_Clear_InvalidCodeAttempts_Cookie_And_SignOut()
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
        var authenticator = new EnableAuthenticator(null!, null!);
        var profileEdit = new ProfileEditModel(Substitute.For<IUserProfileService>(), null!);
        var profilePicture = new ProfilePictureModel(Substitute.For<IProfilePictureService>(), null!, null!);

        register.Input.Should().NotBeNull();
        authenticator.QrCodeVerify.Should().NotBeNull();
        profileEdit.Input.Should().NotBeNull();
        profilePicture.Input.Should().NotBeNull();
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

    private static UserManager<SampleUser> CreateUserManager(IdentityOptions? options = null,
        params IPasswordValidator<SampleUser>[] passwordValidators) => Substitute.For<UserManager<SampleUser>>(
        Substitute.For<IUserStore<SampleUser>>(), Options.Create(options ?? new IdentityOptions()), new PasswordHasher<SampleUser>(),
        Array.Empty<IUserValidator<SampleUser>>(), passwordValidators,
        new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(), Substitute.For<IServiceProvider>(),
        NullLogger<UserManager<SampleUser>>.Instance);

    private static SignInManager<SampleUser> CreateSignInManager(UserManager<SampleUser> users) => Substitute.For<SignInManager<SampleUser>>(
        users, Substitute.For<IHttpContextAccessor>(), Substitute.For<IUserClaimsPrincipalFactory<SampleUser>>(),
        Options.Create(new IdentityOptions()), NullLogger<SignInManager<SampleUser>>.Instance,
        Substitute.For<IAuthenticationSchemeProvider>(), Substitute.For<IUserConfirmation<SampleUser>>());

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
