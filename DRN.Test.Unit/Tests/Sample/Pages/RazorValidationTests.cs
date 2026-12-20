using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Scope;
using static DRN.Test.Unit.Tests.Framework.Hosting.Identity.IdentityUnitTestSupport;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sample.Application.Services.SampleIdentity;
using Sample.Domain.SampleIdentity.Users;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using Sample.Hosted.Helpers;
using Sample.Hosted.Pages.User;
using Sample.Hosted.Pages.User.Management;
using Sample.Hosted.Pages.User.Profile;

namespace DRN.Test.Unit.Tests.Sample.Pages;

public class RazorValidationTests
{
    [Theory]
    [DataInlineUnit]
    public async Task Missing_Profile_User_Should_Keep_The_NotFound_Diagnostic_Private(DrnTestContextUnit context)
    {
        ScopeContext.InitializeForTest(context);
        ScopeContext.Problem.Detail = "Profile unavailable.";
        using var users = CreateUserManager();
        var http = new DefaultHttpContext { RequestServices = context };
        users.GetUserAsync(http.User).Returns((SampleUser?)null);
        var profile = new UserProfileService(users, Substitute.For<IUserProfileRepository>());
        var pictures = Substitute.For<IProfilePictureService>();
        var page = new ProfilePictureModel(pictures, users, null!)
        {
            Input = new ProfilePictureInput { ProfilePicture = Substitute.For<IFormFile>() },
            PageContext = new PageContext { HttpContext = http }
        };

        Func<Task> edit = () => profile.GetUserProfileEditModelAsync(http.User);
        Func<Task> upload = () => page.OnPostAsync();
        await edit.Should().ThrowExactlyAsync<NotFoundException>().WithMessage("User not found");
        await upload.Should().ThrowExactlyAsync<NotFoundException>().WithMessage("User not found");
        ScopeContext.Problem.Detail.Should().Be("Profile unavailable.");
        await pictures.DidNotReceive().CreateProfilePictureAsync(Arg.Any<SampleUser>(), Arg.Any<Stream>(), Arg.Any<long>());
    }

    [Fact]
    public async Task Oversized_Picture_Should_Report_The_Bound_Field_Without_Saving()
    {
        var service = Substitute.For<IProfilePictureService>();
        var upload = Substitute.For<IFormFile>();
        upload.Length.Returns(100 * 1024 + 1);
        var page = new ProfilePictureModel(service, null!, null!)
        {
            Input = new ProfilePictureInput { ProfilePicture = upload },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        (await page.OnPostAsync()).Should().BeOfType<PageResult>();

        page.ModelState.Keys.Should().Equal("Input.ProfilePicture");
        page.ModelState["Input.ProfilePicture"]!.Errors.Should().ContainSingle()
            .Which.ErrorMessage.Should().Be("The uploaded file is too large. Maximum allowed size is 100KB.");
        await service.DidNotReceive().CreateProfilePictureAsync(Arg.Any<SampleUser>(), Arg.Any<Stream>(), Arg.Any<long>());
    }

    [Fact]
    public async Task Rejected_Picture_Should_Show_Safe_Field_Guidance_Without_Refreshing_SignIn()
    {
        using var users = CreateUserManager();
        var signIn = CreateSignInManager(users);
        var user = new SampleUser { Id = "user" };
        users.GetUserAsync(Arg.Any<ClaimsPrincipal>()).Returns(user);
        var service = Substitute.For<IProfilePictureService>();
        service.CreateProfilePictureAsync(user, Arg.Any<Stream>(), 100 * 1024)
            .Returns(Task.FromException(ExceptionFor.Validation("private-storage-diagnostic")));
        using var content = new MemoryStream([0x01]);
        var page = new ProfilePictureModel(service, users, signIn)
        {
            Input = new ProfilePictureInput { ProfilePicture = new FormFile(content, 0, content.Length, "Input.ProfilePicture", "image.jpg") },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        (await page.OnPostAsync()).Should().BeOfType<PageResult>();

        page.ModelState.Keys.Should().Equal("Input.ProfilePicture");
        page.ModelState["Input.ProfilePicture"]!.Errors.Should().ContainSingle()
            .Which.ErrorMessage.Should().Be("Please upload a valid JPEG image no larger than 100KB.")
            .And.NotContain("private-storage-diagnostic");
        _ = service.Received(1).CreateProfilePictureAsync(user, Arg.Any<Stream>(), 100 * 1024);
        await signIn.DidNotReceive().RefreshSignInAsync(Arg.Any<SampleUser>());
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Invalid_Razor_ModelState_Should_Remain_A_Page_Result_Even_For_Htmx(bool htmx)
    {
        var http = new DefaultHttpContext();
        if (htmx) http.Request.Headers["HX-Request"] = "true";
        var page = new ProfilePictureModel(null!, null!, null!)
        {
            Input = new ProfilePictureInput { ProfilePicture = Substitute.For<IFormFile>() },
            PageContext = new PageContext { HttpContext = http }
        };
        page.ModelState.AddModelError("Input.ProfilePicture", "Choose a picture.");

        (await page.OnPostAsync()).Should().BeOfType<PageResult>();

        page.ModelState["Input.ProfilePicture"]!.Errors.Should().ContainSingle()
            .Which.ErrorMessage.Should().Be("Choose a picture.");
        http.Response.StatusCode.Should().Be(200);
        http.Response.ContentType.Should().BeNull();
    }

    [Fact]
    public void Registration_Errors_Should_Keep_Descriptions_At_Form_Level()
    {
        var page = new ValidationPageModel { PageContext = new PageContext { HttpContext = new DefaultHttpContext() } };
        var result = IdentityResult.Failed(
            new IdentityError { Code = "DuplicateEmail", Description = "This email is already registered." },
            new IdentityError { Code = "PasswordTooShort", Description = "Choose a longer password." });

        page.PageWithIdentityErrors(result).Should().BeOfType<PageResult>();

        page.ModelState.Keys.Should().Equal(string.Empty);
        page.ModelState[string.Empty]!.Errors.Select(error => error.ErrorMessage).Should().Equal(
            "This email is already registered.", "Choose a longer password.");
    }

    private static UserManager<SampleUser> CreateEnrollmentManager(IServiceCollection services)
    {
        var users = CreateUserManager();
        services.AddSingleton<IUserStore<SampleUser>>(ConfigureFactorAttempts(users));
        users.SupportsUserTwoFactor.Returns(true);
        users.SupportsUserAuthenticatorKey.Returns(true);
        users.SupportsUserTwoFactorRecoveryCodes.Returns(true);
        users.GetUserIdAsync(Arg.Any<SampleUser>()).Returns(call => call.Arg<SampleUser>().Id);
        return users;
    }

    private static UserManager<SampleUser> CreateEnforcedEnrollmentManager(DrnTestContextUnit services)
    {
        var users = CreateEnrollmentManager(services.ServiceCollection);
        services.ServiceCollection.AddSingleton(AuthenticationClaimConfig.Default);
        services.ServiceCollection.AddSingleton(Options.Create(new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
        }));
        ScopeContext.InitializeForTest(services);
        return users;
    }

    private static SignInManager<SampleUser> CreateEnrollmentSignInManager(UserManager<SampleUser> users)
    {
        var signIn = CreateSignInManager(users);
        signIn.CanSignInAsync(Arg.Any<SampleUser>()).Returns(true);
        return signIn;
    }

    [Theory]
    [DataInlineUnit]
    public async Task Rejected_Authenticator_Code_Should_Target_The_Field_Without_Changing_Mfa(DrnTestContextUnit services)
    {
        var claims = AuthenticationClaimConfig.Default;
        using var users = CreateEnforcedEnrollmentManager(services);
        var signIn = CreateEnrollmentSignInManager(users);
        var user = new SampleUser { Id = "user", Email = "user@example.test" };
        users.GetUserAsync(Arg.Any<ClaimsPrincipal>()).Returns(user);
        users.GetTwoFactorEnabledAsync(user).Returns(false);
        users.GetAuthenticatorKeyAsync(user).Returns("abcdefghijklmnop");
        users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, "123-456").Returns(false);
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(claims.Subject.Type, user.Id),
                new Claim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaSetupRequired)
            ], IdentityConstants.ApplicationScheme))
        };
        var page = new EnableAuthenticator(signIn, services.GetRequiredService<IOptions<AuthorizationOptions>>(), claims)
        {
            QrCodeVerify = new QrCodeVerifyModel { Code = "123-456" },
            PageContext = new PageContext { HttpContext = http }
        };

        (await page.OnPostVerifyAsync()).Should().BeOfType<PageResult>();

        page.ModelState.Keys.Should().Equal("QrCodeVerify.Code");
        page.ModelState["QrCodeVerify.Code"]!.Errors.Should().ContainSingle()
            .Which.ErrorMessage.Should().Be("Verification code is invalid.");
        await users.Received(1).VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, "123-456");
        await users.DidNotReceive().SetTwoFactorEnabledAsync(Arg.Any<SampleUser>(), Arg.Any<bool>());
        await users.DidNotReceive().GenerateNewTwoFactorRecoveryCodesAsync(Arg.Any<SampleUser>(), Arg.Any<int>());
        await signIn.DidNotReceive().SignOutAsync();
    }

    [Fact]
    public async Task Standalone_Enrollment_Should_Use_The_Host_Application_Name_Without_Drn_Settings()
    {
        var environment = Substitute.For<IHostEnvironment>();
        environment.ApplicationName.Returns("Standalone");
        var registrations = new ServiceCollection().AddSingleton(environment);
        using var users = CreateEnrollmentManager(registrations);
        using var services = registrations.BuildServiceProvider();
        var claims = new AuthenticationClaimConfig { Subject = new("account-id") };
        var user = new SampleUser { Id = "user" };
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(claims.Subject.Type, user.Id),
                new Claim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaSetupRequired)
            ], IdentityConstants.ApplicationScheme))
        };
        users.Options.ClaimsIdentity.UserIdClaimType = claims.Subject.Type;
        users.GetUserAsync(http.User).Returns(user);
        users.GetUserNameAsync(user).Returns("account");
        users.GetAuthenticatorKeyAsync(user).Returns("abcdefghijklmnop");
        var page = new EnableAuthenticator(CreateSignInManager(users), Options.Create(new AuthorizationOptions()), claims)
            { PageContext = new PageContext { HttpContext = http } };

        (await page.OnGetAsync()).Should().BeOfType<PageResult>();

        var uri = new Uri(page.AuthenticatorUri, UriKind.Absolute);
        Uri.UnescapeDataString(uri.AbsolutePath).Should().Be("/Standalone:account");
        QueryHelpers.ParseQuery(uri.Query)["issuer"].ToString().Should().Be("Standalone");
    }

    [Theory]
    [DataInlineUnit("mismatch")]
    [DataInlineUnit("missing-user")]
    [DataInlineUnit("missing-key-store")]
    [DataInlineUnit("unsupported")]
    [DataInlineUnit("existing")]
    [DataInlineUnit("count-failed")]
    [DataInlineUnit("unsupported-replacement")]
    public async Task Enrollment_Should_Respect_Account_And_Store_Boundaries(DrnTestContextUnit services, string scenario)
    {
        var claims = AuthenticationClaimConfig.Default;
        var enabled = scenario == "unsupported-replacement";
        var user = new SampleUser { Id = "user" };
        using var users = CreateEnrollmentManager(services.ServiceCollection);
        var manager = CreateEnrollmentSignInManager(users);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(claims.Subject.Type, scenario == "mismatch" ? "another" : user.Id),
            enabled ? new Claim(claims.Mfa.ClaimType, claims.Mfa.ClaimValue) :
                new Claim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaSetupRequired)
        ], IdentityConstants.ApplicationScheme));
        var http = new DefaultHttpContext { RequestServices = services, User = principal };
        users.GetUserAsync(principal).Returns(scenario == "missing-user" ? null : user);
        users.SupportsUserAuthenticatorKey.Returns(scenario != "missing-key-store");
        users.SupportsUserTwoFactorRecoveryCodes.Returns(scenario is "existing" or "count-failed");
        users.GetTwoFactorEnabledAsync(user).Returns(enabled);
        users.CountRecoveryCodesAsync(user).Returns(scenario == "count-failed"
            ? Task.FromException<int>(ExceptionFor.Validation("Count unavailable"))
            : Task.FromResult(2));
        users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, "123456").Returns(true);
        users.SetTwoFactorEnabledAsync(user, true).Returns(IdentityResult.Success);
        var page = new EnableAuthenticator(manager, Options.Create(new AuthorizationOptions()), claims)
        {
            PageContext = new PageContext { HttpContext = http },
            QrCodeVerify = new QrCodeVerifyModel { Code = "123456" }
        };

        var result = await page.OnPostVerifyAsync();

        if (scenario is "mismatch" or "missing-user")
            result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.Logout);
        else if (scenario == "missing-key-store")
            result.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        else
            result.Should().BeOfType<PageResult>();
        var completed = scenario is "unsupported" or "existing" or "count-failed";
        page.SetupCompleted.Should().Be(completed);
        page.HasRecoveryCodes.Should().BeFalse();
        await users.Received(completed ? 1 : 0).SetTwoFactorEnabledAsync(user, true);
        if (scenario is "existing" or "count-failed")
            Received.InOrder(() =>
            {
                _ = users.SetTwoFactorEnabledAsync(user, true);
                _ = users.CountRecoveryCodesAsync(user);
            });
        await manager.Received(completed ? 1 : 0).SignOutAsync();
        await users.DidNotReceive().GenerateNewTwoFactorRecoveryCodesAsync(Arg.Any<SampleUser>(), Arg.Any<int>());
        await users.DidNotReceive().GetAuthenticatorKeyAsync(Arg.Any<SampleUser>());
    }

    [Theory]
    [DataInlineUnit(true, true)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(false, true)]
    public async Task EnableAuthenticator_OnGet_Should_Expose_A_Provisioning_Key_Only_After_Reset_Succeeds(
        DrnTestContextUnit services, bool persisted, bool supportsEmail)
    {
        var claims = AuthenticationClaimConfig.Default;
        using var users = CreateEnforcedEnrollmentManager(services);
        var signIn = CreateEnrollmentSignInManager(users);
        var user = new SampleUser { Id = "user", Email = "user@example.test" };
        users.GetUserAsync(Arg.Any<ClaimsPrincipal>()).Returns(user);
        users.GetTwoFactorEnabledAsync(user).Returns(false);
        users.SupportsUserEmail.Returns(supportsEmail);
        users.GetEmailAsync(user).Returns(user.Email);
        users.GetUserNameAsync(user).Returns("account");
        users.GetAuthenticatorKeyAsync(user).Returns((string?)null, "abcdefghijklmnop");
        users.ResetAuthenticatorKeyAsync(user).Returns(persisted ? IdentityResult.Success : IdentityResult.Failed());
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(claims.Subject.Type, user.Id),
                new Claim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaSetupRequired)
            ], IdentityConstants.ApplicationScheme))
        };
        var page = new EnableAuthenticator(signIn, services.GetRequiredService<IOptions<AuthorizationOptions>>(), claims)
            { PageContext = new PageContext { HttpContext = http } };

        var result = await page.OnGetAsync();
        if (!persisted)
        {
            result.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
            page.AuthenticatorUri.Should().BeEmpty();
            page.SharedKey.Should().BeEmpty();
            await users.Received(1).GetAuthenticatorKeyAsync(user);
            return;
        }

        result.Should().BeOfType<PageResult>();
        page.SharedKey.Should().Be("abcd efgh ijkl mnop");
        var uri = new Uri(page.AuthenticatorUri, UriKind.Absolute);
        uri.Scheme.Should().Be("otpauth");
        uri.Authority.Should().Be("totp");
        var issuer = ScopeContext.Settings.ApplicationName;
        var accountLabel = supportsEmail ? user.Email : "account";
        Uri.UnescapeDataString(uri.AbsolutePath).Should().Be($"/{issuer}:{accountLabel}");
        await users.Received(supportsEmail ? 1 : 0).GetEmailAsync(user);
        var query = QueryHelpers.ParseQuery(uri.Query);
        query["secret"].ToString().Should().Be("ABCDEFGHIJKLMNOP");
        query["issuer"].ToString().Should().Be(issuer);
        query["digits"].ToString().Should().Be("6");
    }

    [Theory]
    [DataInlineUnit]
    public async Task EnableAuthenticator_Should_Not_Generate_Recovery_Codes_Or_SignOut_When_Enable_Fails(DrnTestContextUnit services)
    {
        var claims = AuthenticationClaimConfig.Default;
        using var users = CreateEnforcedEnrollmentManager(services);
        var signIn = CreateEnrollmentSignInManager(users);
        var user = new SampleUser { Id = "user", Email = "user@example.test" };
        users.GetUserAsync(Arg.Any<ClaimsPrincipal>()).Returns(user);
        users.GetTwoFactorEnabledAsync(user).Returns(false);
        users.GetAuthenticatorKeyAsync(user).Returns("abcdefghijklmnop");
        users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, "123 456").Returns(true);
        users.SetTwoFactorEnabledAsync(user, true).Returns(IdentityResult.Failed(new IdentityError { Description = "Store update failed." }));
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(claims.Subject.Type, user.Id),
                new Claim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaSetupRequired)
            ], IdentityConstants.ApplicationScheme))
        };
        var page = new EnableAuthenticator(signIn, services.GetRequiredService<IOptions<AuthorizationOptions>>(), claims)
        {
            QrCodeVerify = new QrCodeVerifyModel { Code = "123 456" },
            PageContext = new PageContext { HttpContext = http }
        };

        (await page.OnPostVerifyAsync()).Should().BeOfType<PageResult>();

        page.ModelState[string.Empty]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should()
            .Be("Unable to enable two-factor authentication. Please try again.");
        page.HasRecoveryCodes.Should().BeFalse();
        await users.DidNotReceive().GenerateNewTwoFactorRecoveryCodesAsync(Arg.Any<SampleUser>(), Arg.Any<int>());
        await signIn.DidNotReceive().SignOutAsync();
    }

    [Theory]
    [DataInlineUnit]
    public async Task EnableAuthenticator_Should_Hide_SharedKey_And_Replace_Recovery_Codes_When_Already_Enabled(
        DrnTestContextUnit services)
    {
        var claims = AuthenticationClaimConfig.Default;
        using var users = CreateEnforcedEnrollmentManager(services);
        var signIn = CreateEnrollmentSignInManager(users);
        var user = new SampleUser { Id = "user", Email = "user@example.test" };
        users.GetUserAsync(Arg.Any<ClaimsPrincipal>()).Returns(user);
        users.GetTwoFactorEnabledAsync(user).Returns(true);
        users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, "123-456").Returns(true);
        users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10).Returns(["aaaaa-bbbbb", "ccccc-ddddd"]);
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(claims.Subject.Type, user.Id),
                new Claim(claims.Mfa.ClaimType, claims.Mfa.ClaimValue)
            ], IdentityConstants.ApplicationScheme))
        };
        var page = new EnableAuthenticator(signIn, services.GetRequiredService<IOptions<AuthorizationOptions>>(), claims)
        {
            QrCodeVerify = new QrCodeVerifyModel { Code = "123-456" },
            PageContext = new PageContext { HttpContext = http }
        };

        (await page.OnGetAsync()).Should().BeOfType<PageResult>();
        page.AuthenticatorEnabled.Should().BeTrue();
        page.SharedKey.Should().BeEmpty();
        page.AuthenticatorUri.Should().BeEmpty();
        await users.DidNotReceive().GetAuthenticatorKeyAsync(Arg.Any<SampleUser>());
        await users.DidNotReceive().ResetAuthenticatorKeyAsync(Arg.Any<SampleUser>());

        (await page.OnPostVerifyAsync()).Should().BeOfType<PageResult>();
        page.SetupCompleted.Should().BeTrue();
        page.HasRecoveryCodes.Should().BeTrue();
        page.RecoveryCodes.Should().Equal("aaaaa-bbbbb", "ccccc-ddddd");
        await users.DidNotReceive().SetTwoFactorEnabledAsync(Arg.Any<SampleUser>(), Arg.Any<bool>());
        await users.Received(1).GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
        await signIn.Received(1).SignOutAsync();
        http.User.Identity?.IsAuthenticated.Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task EnableAuthenticator_Should_Report_Error_Without_SigningOut_When_Recovery_Code_Replacement_Fails(
        DrnTestContextUnit services, bool nullResult)
    {
        var claims = AuthenticationClaimConfig.Default;
        using var users = CreateEnforcedEnrollmentManager(services);
        var signIn = CreateEnrollmentSignInManager(users);
        var logger = Substitute.For<ILogger>();
        logger.IsEnabled(LogLevel.Warning).Returns(true);
        signIn.Logger = logger;
        var user = new SampleUser { Id = "user", Email = "user@example.test" };
        users.GetUserAsync(Arg.Any<ClaimsPrincipal>()).Returns(user);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.GetTwoFactorEnabledAsync(user).Returns(true);
        users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, "123-456").Returns(true);
        IEnumerable<string>? emptyResult = nullResult ? null : [];
        users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10).Returns(emptyResult);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(claims.Subject.Type, user.Id),
                new Claim(claims.Mfa.ClaimType, claims.Mfa.ClaimValue)
            ], IdentityConstants.ApplicationScheme))
        };
        http.Features.Set<IScopedLog>(log);
        var page = new EnableAuthenticator(signIn, services.GetRequiredService<IOptions<AuthorizationOptions>>(), claims)
        {
            QrCodeVerify = new QrCodeVerifyModel { Code = "123-456" },
            PageContext = new PageContext { HttpContext = http }
        };

        (await page.OnPostVerifyAsync()).Should().BeOfType<PageResult>();

        page.AuthenticatorEnabled.Should().BeTrue();
        page.SetupCompleted.Should().BeFalse();
        page.HasRecoveryCodes.Should().BeFalse();
        page.ModelState[string.Empty]!.Errors.Should().ContainSingle()
            .Which.ErrorMessage.Should().Be("Unable to generate recovery codes. Please try again.");
        await users.DidNotReceive().SetTwoFactorEnabledAsync(Arg.Any<SampleUser>(), Arg.Any<bool>());
        await signIn.DidNotReceive().SignOutAsync();
        log.HasWarning.Should().BeFalse();
        log.EventId.Should().Be(HostingLogEvents.IdentityRecovery.Id);
        log.EventOutcome.Should().Be("failed");
        log.EventReason.Should().Be("recovery_codes_generation_failed");
        log.GetLogs()["IdentityAuditUserId"].Should().Be(user.Id);
        logger.ReceivedCalls().Should().ContainSingle(call =>
            call.GetMethodInfo().Name == nameof(ILogger.Log) &&
            Equals(call.GetArguments()[0], LogLevel.Warning) &&
            Equals(call.GetArguments()[1], HostingLogEvents.IdentityRecovery));
    }

    [Theory]
    [DataInlineUnit]
    public async Task EnableAuthenticator_Should_Complete_Enrollment_With_Failed_Recovery_Audit_When_Initial_Code_Generation_Fails(
        DrnTestContextUnit services)
    {
        var claims = AuthenticationClaimConfig.Default;
        using var users = CreateEnforcedEnrollmentManager(services);
        var signIn = CreateEnrollmentSignInManager(users);
        var user = new SampleUser { Id = "user", Email = "user@example.test" };
        users.GetUserAsync(Arg.Any<ClaimsPrincipal>()).Returns(user);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.GetTwoFactorEnabledAsync(user).Returns(false);
        users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, "123-456").Returns(true);
        users.SetTwoFactorEnabledAsync(user, true).Returns(IdentityResult.Success);
        users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10).Returns((IEnumerable<string>?)null);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(claims.Subject.Type, user.Id),
                new Claim(ClaimTypes.AuthenticationMethod, MfaClaimValues.MfaSetupRequired)
            ], IdentityConstants.ApplicationScheme))
        };
        http.Features.Set<IScopedLog>(log);
        var page = new EnableAuthenticator(signIn, services.GetRequiredService<IOptions<AuthorizationOptions>>(), claims)
        {
            QrCodeVerify = new QrCodeVerifyModel { Code = "123-456" },
            PageContext = new PageContext { HttpContext = http }
        };

        (await page.OnPostVerifyAsync()).Should().BeOfType<PageResult>();

        page.AuthenticatorEnabled.Should().BeFalse();
        page.SetupCompleted.Should().BeTrue();
        page.HasRecoveryCodes.Should().BeFalse();
        await signIn.Received(1).SignOutAsync();
        http.User.Identity?.IsAuthenticated.Should().BeFalse();
        log.HasWarning.Should().BeFalse();
        log.EventId.Should().Be(HostingLogEvents.IdentityFactorChanged.Id);
        log.EventOutcome.Should().Be("enabled");
        log.EventReason.Should().Be("authenticator_enabled");
        var logs = log.GetLogs();
        logs["IdentityAuditUserId"].Should().Be(user.Id);
        ((List<object>)logs["AdditionalEvents"]).Should().Equal(
            new ScopeEvent(HostingLogEvents.IdentityRecovery, "failed", "recovery_codes_generation_failed"),
            new ScopeEvent(HostingLogEvents.IdentityRevocation, "forced", "enrollment_sign_out"));
    }

    [Fact]
    public void ResendConfirmationEmail_Should_Inherit_Framework_Base_Attributes()
    {
        typeof(ResendConfirmationEmailModel).Should().BeDerivedFrom<ResendConfirmationEmailPageModel<SampleUser>>();
        var resendCache = typeof(ResendConfirmationEmailModel).GetCustomAttribute<ResponseCacheAttribute>(inherit: true);
        resendCache.Should().NotBeNull();
        resendCache!.NoStore.Should().BeTrue();
        typeof(ResendConfirmationEmailModel).GetCustomAttribute<AllowAnonymousAttribute>(inherit: true).Should().NotBeNull();
    }

    [Theory]
    [DataInlineUnit]
    public void Failed_Email_Posts_Should_Discard_An_Unread_Success_Receipt(DrnTestContextUnit services)
    {
        var queue = new RegistrationEmailQueue();
        queue.Requests.Complete();
        services.ServiceCollection.AddSingleton(queue);
        ScopeContext.InitializeForTest(services);
        const string email = "owner@example.test";
        var resend = new ResendConfirmationEmailModel
        {
            Email = email, ResendRequested = true,
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };
        var forgot = new ForgotPasswordModel
        {
            Email = email, Requested = true,
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        resend.OnPost().Should().BeOfType<PageResult>();
        resend.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        resend.ResendRequested.Should().BeFalse();
        forgot.OnPost().Should().BeOfType<PageResult>();
        forgot.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        forgot.Requested.Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit("user@example.test", false, StatusCodes.Status302Found)]
    [DataInlineUnit("not-an-email", false, StatusCodes.Status200OK)]
    [DataInlineUnit("user@example.test", true, StatusCodes.Status503ServiceUnavailable)]
    public void ResendConfirmationEmailModel_Should_Handle_Queue_Admission_Via_Framework_Base(
        DrnTestContextUnit services, string email, bool queueUnavailable, int expectedOutcome)
    {
        var queue = new RegistrationEmailQueue();
        if (queueUnavailable)
            queue.Requests.Complete();
        services.ServiceCollection.AddSingleton(queue);
        ScopeContext.InitializeForTest(services);

        var page = new ResendConfirmationEmailModel
        {
            Email = email,
            PageContext = new PageContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        var result = page.OnPost();

        if (expectedOutcome == StatusCodes.Status302Found)
        {
            result.Should().BeOfType<RedirectToPageResult>().Which.PageName.Should().Be(Get.Page.User.ResendConfirmationEmail);
            page.ResendRequested.Should().BeTrue();
        }
        else if (expectedOutcome == StatusCodes.Status503ServiceUnavailable)
        {
            result.Should().BeOfType<PageResult>();
            page.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
            page.ModelState[string.Empty]!.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Contain("temporarily unavailable");
            page.ResendRequested.Should().BeFalse();
        }
        else
        {
            result.Should().BeOfType<PageResult>();
            page.ModelState[nameof(ResendConfirmationEmailModel.Email)]!.Errors.Should().ContainSingle()
                .Which.ErrorMessage.Should().Be("Enter a valid email address.");
            page.ResendRequested.Should().BeFalse();
        }
    }

    private sealed class ValidationPageModel : PageModel;
}
