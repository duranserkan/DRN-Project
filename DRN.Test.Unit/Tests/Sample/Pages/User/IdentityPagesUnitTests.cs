using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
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
using Sample.Hosted.Helpers;
using Sample.Hosted.Pages.User;
using Sample.Hosted.Pages.User.Management;
using Sample.Hosted.Pages.User.Profile;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using IdentitySignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace DRN.Test.Unit.Tests.Sample.Pages.User;

public class IdentityPagesUnitTests
{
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
        var model = new LoginModel(signInManager, userManager, CreateAuthorizationOptions(mfaEnforced), TimeProvider.System, AuthenticationClaimConfig.Default, Substitute.For<IIdentityConfirmationService>())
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

        var model = new LoginModel(signInManager, userManager, CreateAuthorizationOptions(true), clock, AuthenticationClaimConfig.Default, Substitute.For<IIdentityConfirmationService>())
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
    [DataInlineUnit(false, "Invalid login attempt.")]
    [DataInlineUnit(true, "Confirmation is required to log in. Please confirm your email.")]
    public async Task Login_OnPost_When_CanSignIn_Is_False_Should_Check_Password_Once_Before_Confirmation_Errors(
        bool passwordValid, string expectedMessage)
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
        userManager.GetEmailAsync(user).Returns(user.Email);
        var confirmation = Substitute.For<IIdentityConfirmationService>();
        var model = new LoginModel(signInManager, userManager, CreateAuthorizationOptions(true), TimeProvider.System, AuthenticationClaimConfig.Default, confirmation)
        {
            Input = new LoginInput { Email = "user@example.com", Password = "Password!1" },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        var result = await model.OnPostAsync();

        result.Should().BeOfType<PageResult>();
        model.ModelState[string.Empty]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Be(expectedMessage);
        await userManager.Received(1).CheckPasswordAsync(user, "Password!1");
        await signInManager.DidNotReceive().PasswordSignInAsync(Arg.Any<SampleUser>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<bool>());
        await confirmation.Received(passwordValid ? 1 : 0).SendConfirmationEmailAsync(user, userManager, model.HttpContext,
            Get.Endpoint.User.Identity.RegisterController.ConfirmEmail, user.Email!);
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

        var model = new LoginModel(signInManager, userManager, CreateAuthorizationOptions(true), clock, AuthenticationClaimConfig.Default, Substitute.For<IIdentityConfirmationService>())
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
            AuthenticationClaimConfig.Default, Substitute.For<IIdentityConfirmationService>())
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

    [Theory]
    [DataInlineUnit(false, true, false, false, true)]
    [DataInlineUnit(false, false, true, false, true)]
    [DataInlineUnit(false, false, false, true, false)]
    [DataInlineUnit(true, false, false, false, false)]
    public async Task Register_OnPost_Should_Check_CanSignIn_And_Send_Confirmation_Email_When_Required(
        bool canSignIn, bool requireConfirmedAccount, bool requireConfirmedEmail, bool requireConfirmedPhone, bool shouldSendEmail)
    {
        var now = new DateTimeOffset(2026, 12, 4, 17, 10, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(now);
        using var userManager = CreateUserManager();
        var signInManager = CreateSignInManager(userManager);
        var confirmationService = Substitute.For<IIdentityConfirmationService>();
        userManager.CreateAsync(Arg.Any<SampleUser>(), "Password!1").Returns(IdentityResult.Success);
        userManager.GetEmailAsync(Arg.Any<SampleUser>()).Returns("newuser@example.com");
        signInManager.CanSignInAsync(Arg.Any<SampleUser>()).Returns(canSignIn);

        AuthenticationProperties? issuedProperties = null;
        signInManager.SignInAsync(Arg.Any<SampleUser>(), Arg.Do<AuthenticationProperties>(props => issuedProperties = props), MfaClaimValues.MfaSetupRequired)
            .Returns(Task.CompletedTask);

        var httpContext = new DefaultHttpContext();
        var signIn = signInManager.Options.SignIn;
        signIn.RequireConfirmedAccount = requireConfirmedAccount;
        signIn.RequireConfirmedEmail = requireConfirmedEmail;
        signIn.RequireConfirmedPhoneNumber = requireConfirmedPhone;
        var model = new RegisterModel(userManager, signInManager, confirmationService, clock)
        {
            Input = new RegisterInput { Email = "newuser@example.com", Password = "Password!1", ConfirmPassword = "Password!1" },
            PageContext = new PageContext { HttpContext = httpContext },
            TempData = new TempDataDictionary(httpContext, Substitute.For<ITempDataProvider>())
        };

        var result = await model.OnPostAsync();

        if (canSignIn)
        {
            result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/User/Management/EnableAuthenticator");
            issuedProperties.Should().NotBeNull();
            issuedProperties!.AllowRefresh.Should().BeFalse();
            issuedProperties.ExpiresUtc.Should().Be(now.AddMinutes(5));
            await confirmationService.DidNotReceiveWithAnyArgs().SendConfirmationEmailAsync<SampleUser>(
                default!, default!, default!, default!, default!, default);
            return;
        }

        result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be("/User/Login");
        model.TempData[Get.TempDataKeys.StatusMessage].Should().NotBeNull();
        if (shouldSendEmail)
        {
            await confirmationService.Received(1).SendConfirmationEmailAsync(
                Arg.Any<SampleUser>(),
                userManager,
                httpContext,
                Get.Endpoint.User.Identity.RegisterController.ConfirmEmail,
                "newuser@example.com",
                false);
        }
        else
        {
            await confirmationService.DidNotReceiveWithAnyArgs().SendConfirmationEmailAsync<SampleUser>(
                default!, default!, default!, default!, default!, default);
        }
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
        var register = new RegisterModel(null!, null!, null!, TimeProvider.System);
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

    private static UserManager<SampleUser> CreateUserManager() => Substitute.For<UserManager<SampleUser>>(
        Substitute.For<IUserStore<SampleUser>>(), Options.Create(new IdentityOptions()), new PasswordHasher<SampleUser>(),
        Array.Empty<IUserValidator<SampleUser>>(), Array.Empty<IPasswordValidator<SampleUser>>(),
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
