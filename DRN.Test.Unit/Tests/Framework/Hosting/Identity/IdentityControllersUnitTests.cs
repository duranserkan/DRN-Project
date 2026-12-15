using System.Text;
using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Scope;
using static DRN.Test.Unit.Tests.Framework.Hosting.Identity.IdentityUnitTestSupport;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sample.Hosted.Controllers.User;
using Sample.Hosted.Identity;
using Sample.Hosted.Settings;
using Sample.Domain.SampleIdentity.Users;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using IdentitySignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public partial class IdentityControllersUnitTests
{
    [Fact]
    public void Validation_Problem_Should_Keep_Descriptions_In_Order_For_Each_Error_Code()
    {
        var result = IdentityResult.Failed(
            new IdentityError { Code = "Password", Description = "Too short" },
            new IdentityError { Code = "Email", Description = "Invalid address" },
            new IdentityError { Code = "Password", Description = "Missing digit" });

        var errors = IdentityApiHelper.CreateValidationProblem(result).ProblemDetails.Errors;

        errors.Should().HaveCount(2);
        errors["Password"].Should().Equal("Too short", "Missing digit");
        errors["Email"].Should().Equal("Invalid address");
    }

    [Theory]
    [DataInlineUnit(null, "RequestVerificationToken")]
    [DataInlineUnit("req-token", null)]
    public void Management_Should_Reject_Incomplete_Antiforgery_Configuration(
        DrnTestContextUnit services, string? token, string? header)
    {
        var antiforgery = Substitute.For<IAntiforgery>();
        antiforgery.GetAndStoreTokens(Arg.Any<HttpContext>())
            .Returns(new AntiforgeryTokenSet(token, "cookie-token", "__RequestVerificationToken", header));
        services.ServiceCollection.AddSingleton(antiforgery);
        ScopeContext.InitializeForTest(services);
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("app.example.test");
        http.Request.Headers.Origin = "https://app.example.test";
        var controller = new SampleIdentityManagementController { ControllerContext = new ControllerContext { HttpContext = http } };

        Action getToken = () => controller.GetAntiforgeryToken();
        getToken.Should().ThrowExactly<ConfigurationException>().WithMessage("*antiforgery header*request token*");
        ScopeContext.Problem.Detail.Should().BeNull();
    }

    [Theory]
    [DataInlineUnit("same-origin", true)]
    [DataInlineUnit("cross-site", false)]
    [DataInlineUnit("empty-origin", false)]
    [DataInlineUnit("repeated-fetch-site", false)]
    public void GetAntiforgeryToken_Should_Enforce_Request_Origin_Headers_Directly(
        DrnTestContextUnit services, string scenario, bool allowed)
    {
        var antiforgery = Substitute.For<IAntiforgery>();
        antiforgery.GetAndStoreTokens(Arg.Any<HttpContext>())
            .Returns(new AntiforgeryTokenSet("req-token", "cookie-token", "__RequestVerificationToken", "RequestVerificationToken"));
        services.ServiceCollection.AddSingleton(antiforgery);
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("app.example.test");
        if (scenario == "same-origin")
        {
            http.Request.Headers["Sec-Fetch-Site"] = "same-origin";
            http.Request.Headers.Origin = "https://app.example.test";
        }
        else if (scenario == "cross-site")
            http.Request.Headers["Sec-Fetch-Site"] = "cross-site";
        else if (scenario == "empty-origin")
            http.Request.Headers.Origin = "";
        else if (scenario == "repeated-fetch-site")
            http.Request.Headers["Sec-Fetch-Site"] = new Microsoft.Extensions.Primitives.StringValues(["same-origin", "same-origin"]);

        var controller = new SampleIdentityManagementController { ControllerContext = new ControllerContext { HttpContext = http } };

        var result = controller.GetAntiforgeryToken();

        if (allowed)
        {
            var token = result.Should().BeOfType<Ok<AntiforgeryTokenResponse>>().Which.Value!;
            token.HeaderName.Should().Be("RequestVerificationToken");
            token.RequestToken.Should().Be("req-token");
        }
        else
        {
            result.Should().BeOfType<StatusCodeHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
            antiforgery.DidNotReceiveWithAnyArgs().GetAndStoreTokens(default!);
        }
    }

    [Theory]
    [DataInlineUnit("Alias <user@example.test>")]
    [DataInlineUnit("user @example.test")]
    public async Task PostInfo_Should_Reject_Invalid_New_Email_Before_Changing_Account_Or_Sending(DrnTestContextUnit services, string address)
    {
        using var users = CreateUserManager();
        var (controller, _, _) = CreateMfaController(services, users);
        var confirmation = services.GetRequiredService<IIdentityConfirmationService>();

        var result = await controller.PostInfo(new InfoRequest { NewEmail = address, OldPassword = "old", NewPassword = "new" });

        result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey("InvalidEmail");
        await users.DidNotReceiveWithAnyArgs().ChangePasswordAsync(default!, default!, default!);
        confirmation.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Management_Should_Reject_A_Subject_That_Does_Not_Match_The_Authenticated_Account(
        DrnTestContextUnit services, bool differentIssuer)
    {
        using var users = CreateUserManager();
        var (controller, user, _) = CreateMfaController(services, users);
        var http = controller.HttpContext;
        var shadow = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, differentIssuer ? user.Id : "other",
            ClaimValueTypes.String, differentIssuer ? "other-issuer" : ClaimsIdentity.DefaultIssuer)]);
        http.User = new ClaimsPrincipal([shadow, (ClaimsIdentity)http.User.Identity!]);

        (await controller.GetInfo()).Should().BeOfType<NotFound>();
        (await controller.PostInfo(new InfoRequest { NewEmail = "new@example.com" })).Should().BeOfType<NotFound>();
        (await controller.TwoFactorAuth(new TwoFactorRequest { Enable = false })).Should().BeOfType<NotFound>();
        await users.DidNotReceive().GetUserAsync(Arg.Any<ClaimsPrincipal>());
    }

    [Fact]
    public void Password_Recovery_Should_Allow_Anonymous_Access_Only_On_Recovery_Actions()
    {
        typeof(IdentityPasswordControllerBase<>).GetCustomAttribute<ApiControllerAttribute>().Should().NotBeNull();
        typeof(SampleIdentityPasswordController).GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
        typeof(SampleIdentityPasswordController).GetMethod(nameof(SampleIdentityPasswordController.Reset))!
            .GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull();
        typeof(SampleIdentityPasswordController).GetMethod(nameof(SampleIdentityPasswordController.Forgot))!
            .GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull();

        AssertValidationProblem400Metadata(typeof(IdentityPasswordControllerBase<>), nameof(IdentityPasswordControllerBase<SampleUser>.Reset));
        AssertValidationProblem400Metadata(typeof(IdentityPasswordControllerBase<>), nameof(IdentityPasswordControllerBase<SampleUser>.Forgot));
        AssertValidationProblem400Metadata(typeof(IdentityRegisterControllerBase<>), nameof(IdentityRegisterControllerBase<SampleUser>.ResendConfirmationEmail));
    }

    [Theory]
    [DataInlineUnit]
    public async Task Login_Refresh_And_PostInfo_Should_Return_ValidationProblem_When_ModelState_Is_Invalid(DrnTestContextUnit services)
    {
        using var users = CreateUserManager();
        var (management, _, _) = CreateMfaController(services, users);
        var login = new SampleIdentityLoginController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };

        login.ModelState.AddModelError("Email", "Required");
        (await login.Login(new LoginRequest { Email = "", Password = "" }, false, false)).Should().BeOfType<ValidationProblem>();
        (await login.Refresh(new RefreshRequest { RefreshToken = "" })).Should().BeOfType<ValidationProblem>();

        management.ModelState.AddModelError("NewEmail", "Invalid");
        (await management.PostInfo(new InfoRequest())).Should().BeOfType<ValidationProblem>();
        await users.DidNotReceive().GetUserAsync(Arg.Any<ClaimsPrincipal>());
    }

    [Theory]
    [DataInlineUnit("bad!name@example.com", true)]
    [DataInlineUnit("inuse@example.com", false)]
    public async Task PostInfo_Should_Not_Send_A_Change_Link_For_An_Unusable_UserName(
        DrnTestContextUnit services, string destination, bool invalidCharacters)
    {
        using var users = CreateUserManager();
        services.ServiceCollection.AddSingleton(new InitialAdminRegistration(
            new IdentityConfig(), Substitute.For<IUserAdminRepository>(), users));
        var (controller, user, _) = CreateMfaController(services, users);
        users.GetEmailAsync(user).Returns("old@example.com");
        users.FindByEmailAsync(destination).Returns((SampleUser?)null);
        users.FindByNameAsync(destination).Returns(new SampleUser());
        users.FindByIdAsync(user.Id).Returns(user);
        users.IsEmailConfirmedAsync(user).Returns(true);

        var result = await controller.PostInfo(new InfoRequest { NewEmail = destination, OldPassword = "old" });

        if (invalidCharacters) result.Should().BeOfType<ValidationProblem>();
        else result.Should().BeOfType<Ok<InfoResponse>>();
        var queue = services.GetRequiredService<RegistrationEmailQueue>();
        queue.Requests.Complete();
        await queue.Requests.RunAsync((request, _) => request.DeliverAsync(controller.HttpContext), Timeout.InfiniteTimeSpan);
        if (!invalidCharacters) await users.Received(1).FindByNameAsync(destination);
        var confirmation = controller.HttpContext.RequestServices.GetRequiredService<IIdentityConfirmationService>();
        await confirmation.DidNotReceiveWithAnyArgs().SendConfirmationEmailAsync<SampleUser>(default!, default!, default!, default!, default!);
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task PostInfo_Should_Preserve_A_Committed_Password_Change_When_Dispatch_Fails(DrnTestContextUnit services, bool throws)
    {
        using var users = CreateUserManager();
        services.ServiceCollection.AddSingleton(new InitialAdminRegistration(
            new IdentityConfig(), Substitute.For<IUserAdminRepository>(), users));
        var (controller, user, _) = CreateMfaController(services, users);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        controller.HttpContext.Features.Set<IScopedLog>(log);
        var queue = services.GetRequiredService<RegistrationEmailQueue>();
        users.GetEmailAsync(user).Returns("old@example.com");
        users.IsEmailConfirmedAsync(user).Returns(true);
        if (throws)
        {
            users.SupportsUserSecurityStamp.Returns(true);
            users.GetSecurityStampAsync(user).Returns(Task.FromException<string>(new InvalidOperationException("new@example.com")));
        }
        users.ChangePasswordAsync(user, "old", "new").Returns(_ =>
        {
            if (!throws) queue.Requests.Complete();
            return IdentityResult.Success;
        });

        var result = await controller.PostInfo(new InfoRequest
        {
            OldPassword = "old", NewPassword = "new", NewEmail = "new@example.com"
        });

        result.Should().BeOfType<Ok<InfoResponse>>().Which.Value!.Email.Should().Be("old@example.com");
        await users.Received(1).ChangePasswordAsync(user, "old", "new");
        log.EventReason.Should().Be("password_changed");
        var logs = log.GetLogs();
        logs["IdentityMailFailure"].Should().Be(throws ? nameof(InvalidOperationException) : "QueueRejected");
        System.Text.Json.JsonSerializer.Serialize(logs).Should().NotContain("new@example.com");
        ((List<object>)logs["AdditionalEvents"]).Should().Contain(
            new ScopeEvent(HostingLogEvents.IdentityRevocation, "failed", "email_change_dispatch_failed"));
    }

    [Theory]
    [DataInlineUnit]
    public async Task PostInfo_Should_Distinguish_A_Recipient_Cooldown_From_A_Failed_Email_Change(DrnTestContextUnit services)
    {
        const string destination = "new@example.com";
        using var users = CreateUserManager();
        services.ServiceCollection.AddSingleton(new InitialAdminRegistration(new IdentityConfig(), Substitute.For<IUserAdminRepository>(), users));
        var (controller, user, _) = CreateMfaController(services, users);
        users.GetEmailAsync(user).Returns("old@example.com");
        users.SupportsUserSecurityStamp.Returns(true);
        users.GetSecurityStampAsync(user).Returns("stamp");
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var http = controller.HttpContext;
        http.Features.Set<IScopedLog>(log);
        var queue = services.GetRequiredService<RegistrationEmailQueue>();
        queue.MarkDelivered(new RegistrationEmailKey(typeof(SampleUser), http.Request.Host, http.Request.PathBase.Value,
            string.Empty, destination.ToUpperInvariant(), false, user.Id) { SecurityStamp = "stamp" });

        var result = await controller.PostInfo(new InfoRequest { OldPassword = "old", NewEmail = destination });

        result.Should().BeOfType<Ok<InfoResponse>>();
        log.EventOutcome.Should().Be("suppressed");
        log.EventReason.Should().Be("email_change_suppressed");
        log.GetLogs()["IdentityMailSuppressionReason"].Should().Be("RecipientCooldown");
        log.GetLogs().Should().NotContainKey("IdentityMailFailure");
    }

    [Theory]
    [DataInlineUnit("caller-limit")]
    [DataInlineUnit("custom-policy")]
    [DataInlineUnit("caller-limit-password-failed")]
    public async Task PostInfo_Should_Audit_EmailChangeSuppressed_On_CallerLimit_And_Custom_Suppression_Only_When_Accepted(
        DrnTestContextUnit services, string scenario)
    {
        const string destination = "reserved@example.com";
        using var users = CreateUserManager();
        var config = new IdentityConfig { InitialSystemAdminEmail = scenario == "custom-policy" ? destination : null };
        var admins = Substitute.For<IUserAdminRepository>();
        admins.IsInitialSetupCompleteAsync().Returns(false);
        services.ServiceCollection.AddSingleton(new InitialAdminRegistration(config, admins, users));
        var (controller, user, _) = CreateMfaController(services, users);
        users.GetEmailAsync(user).Returns("old@example.com");
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var http = controller.HttpContext;
        http.Features.Set<IScopedLog>(log);
        var queue = services.GetRequiredService<RegistrationEmailQueue>();
        if (scenario is "caller-limit" or "caller-limit-password-failed")
        {
            var ip = System.Net.IPAddress.Parse("198.51.100.77");
            http.Connection.RemoteIpAddress = ip;
            for (var i = 0; i < 5; i++)
            {
                var probe = new DefaultHttpContext { Connection = { RemoteIpAddress = ip } };
                queue.TryEnqueue<SampleUser>(probe, $"probe-{i}@example.com", controller.EmailEndpoint).Should().BeTrue();
            }
        }
        if (scenario == "caller-limit-password-failed")
            users.ChangePasswordAsync(user, "old", "weak").Returns(
                IdentityResult.Failed(new IdentityError { Code = "PasswordTooShort", Description = "Too short." }));

        var result = await controller.PostInfo(new InfoRequest
        {
            OldPassword = "old",
            NewEmail = destination,
            NewPassword = scenario == "caller-limit-password-failed" ? "weak" : null
        });

        if (scenario == "caller-limit-password-failed")
        {
            result.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey("PasswordTooShort");
            log.Event.Should().BeNull();
            return;
        }

        result.Should().BeOfType<Ok<InfoResponse>>();
        log.EventId.Should().Be(HostingLogEvents.IdentityRevocation.Id);
        log.EventOutcome.Should().Be("suppressed");
        log.EventReason.Should().Be("email_change_suppressed");
        log.GetLogs()["IdentityAuditUserId"].Should().Be(user.Id);
        if (scenario == "caller-limit")
            log.GetLogs()["IdentityMailSuppressionReason"].Should().Be("CallerLimit");
    }

    [Theory]
    [DataInlineUnit(false, false)]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(true, true)]
    public async Task PostInfo_Should_Audit_EmailChangeRequested_And_Deliver_Only_While_The_Stamp_Is_Current(
        DrnTestContextUnit services, bool rotateStamp, bool retry)
    {
        using var users = CreateUserManager();
        services.ServiceCollection.AddSingleton(new InitialAdminRegistration(
            new IdentityConfig(), Substitute.For<IUserAdminRepository>(), users));
        var (controller, user, _) = CreateMfaController(services, users, userId: "12-34");
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        controller.HttpContext.Features.Set<IScopedLog>(log);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.GetEmailAsync(user).Returns("old@example.com");
        users.IsEmailConfirmedAsync(user).Returns(true);
        users.FindByIdAsync(user.Id).Returns(user);
        users.SupportsUserSecurityStamp.Returns(true);
        users.GetSecurityStampAsync(user).Returns("initial");
        users.FindByEmailAsync("new@example.com").Returns((SampleUser?)null);
        users.FindByNameAsync("new@example.com").Returns((SampleUser?)null);

        (await controller.PostInfo(new InfoRequest { NewEmail = "new@example.com" })).Should().BeOfType<ValidationProblem>();
        var result = await controller.PostInfo(new InfoRequest { NewEmail = "new@example.com", OldPassword = "old" });

        result.Should().BeOfType<Ok<InfoResponse>>();
        log.EventId.Should().Be(HostingLogEvents.IdentityRevocation.Id);
        log.EventOutcome.Should().Be("initiated");
        log.EventReason.Should().Be("email_change_requested");
        log.GetLogs()["IdentityAuditUserId"].Should().Be(user.Id);
        var confirmation = services.GetRequiredService<IIdentityConfirmationService>();
        confirmation.ReceivedCalls().Should().BeEmpty();
        if (rotateStamp) users.GetSecurityStampAsync(user).Returns("rotated");
        if (retry)
        {
            var repeated = await controller.PostInfo(new InfoRequest { NewEmail = "new@example.com", OldPassword = "old" });
            repeated.Should().BeOfType<Ok<InfoResponse>>();
        }
        var queue = services.GetRequiredService<RegistrationEmailQueue>();
        queue.Requests.Complete();
        await queue.Requests.RunAsync((request, _) =>
        {
            request.Diagnostics.ChangeUserId.Should().Be(user.Id);
            request.Diagnostics.OriginCorrelationId.Should().Be(log.CorrelationId);
            return request.DeliverAsync(controller.HttpContext);
        }, Timeout.InfiniteTimeSpan);
        var deliveries = !rotateStamp || retry ? 1 : 0;
        await users.Received(rotateStamp && retry ? 2 : 1).FindByIdAsync(user.Id);
        await users.Received(deliveries).FindByEmailAsync("new@example.com");
        await users.Received(deliveries).FindByNameAsync("new@example.com");
        await confirmation.Received(deliveries).SendConfirmationEmailAsync(user, users, controller.HttpContext,
            controller.EmailEndpoint, "new@example.com", isChange: true);
    }

    [Theory]
    [DataInlineUnit(false, null, null)]
    [DataInlineUnit(true, null, null)]
    [DataInlineUnit(false, "another-user", "initial")]
    [DataInlineUnit(false, "u1", "rotated")]
    public async Task Delivered_Email_Change_Should_Only_Cool_Down_The_Same_Message(
        DrnTestContextUnit services, bool recovery, string? account, string? stamp)
    {
        const string destination = "new@example.com";
        using var users = CreateUserManager();
        var (controller, user, _) = CreateMfaController(services, users);
        var http = controller.HttpContext;
        var endpoint = controller.EmailEndpoint;
        var queue = services.GetRequiredService<RegistrationEmailQueue>();
        users.FindByIdAsync(user.Id).Returns(user);
        users.IsEmailConfirmedAsync(user).Returns(true);
        users.SupportsUserSecurityStamp.Returns(true);
        users.GetSecurityStampAsync(user).Returns("initial");
        users.FindByEmailAsync(destination).Returns((SampleUser?)null);
        users.FindByNameAsync(destination).Returns((SampleUser?)null);
        users.GetEmailAsync(user).Returns("old@example.com");

        queue.TryEnqueue<SampleUser>(http, destination, endpoint, user.Id, "initial", out _).Should().BeTrue();
        // The next item runs after the delivered change has left the pending set.
        queue.TryEnqueue<SampleUser>(http, "next@example.com", null).Should().BeTrue();
        var processed = 0;
        await queue.Requests.RunAsync(async (request, _) =>
        {
            processed++;
            if (processed == 1)
                await request.DeliverAsync(http);
            else if (processed == 2)
            {
                queue.TryEnqueue<SampleUser>(http, destination, endpoint, user.Id, "initial", out var duplicate).Should().BeTrue();
                duplicate.Should().BeTrue();
                queue.TryEnqueue<SampleUser>(http, destination, recovery ? null : endpoint,
                    account, stamp, out var suppressed).Should().BeTrue();
                suppressed.Should().BeFalse();
                queue.Requests.Complete();
            }
        }, Timeout.InfiniteTimeSpan, cancellationToken: TestContext.Current.CancellationToken);
        processed.Should().Be(3);
    }

    private readonly record struct MfaControllerContext(SampleIdentityManagementController Controller, SampleUser User,
        SignInManager<SampleUser> SignInManager);

    private static MfaControllerContext CreateMfaController(DrnTestContextUnit services, UserManager<SampleUser> users,
        string? scheme = null, string userId = "u1", bool enforceMfa = true)
    {
        var store = ConfigureFactorAttempts(users);
        services.ServiceCollection.AddSingleton<IUserStore<SampleUser>>(store);
        var authenticationScheme = scheme ?? IdentityConstants.BearerScheme;
        var claims = AuthenticationClaimConfig.Default;
        var authOptions = new AuthorizationOptions
        {
            DefaultPolicy = enforceMfa
                ? new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
                : new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()
        };
        var user = new SampleUser { Id = userId };
        users.GetUserAsync(Arg.Any<ClaimsPrincipal>()).Returns(user);
        users.GetUserIdAsync(user).Returns(user.Id);
        users.SupportsUserTwoFactor.Returns(true);
        users.SupportsUserAuthenticatorKey.Returns(true);
        users.SupportsUserTwoFactorRecoveryCodes.Returns(true);
        var signInManager = CreateSignInManager(users);
        signInManager.CanSignInAsync(user).Returns(true);
        signInManager.CheckPasswordSignInAsync(user, "old", true).Returns(IdentitySignInResult.Success);
        services.ServiceCollection.AddSingleton(signInManager);
        services.ServiceCollection.AddSingleton(Substitute.For<IIdentityConfirmationService>());
        services.ServiceCollection.AddSingleton<RegistrationEmailQueue>();
        services.ServiceCollection.AddSingleton(users);
        services.ServiceCollection.AddSingleton(Options.Create(authOptions));
        services.ServiceCollection.AddSingleton(claims);
        ScopeContext.InitializeForTest(services);

        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(claims.Subject.Type, user.Id),
                new Claim(claims.Mfa.ClaimType, claims.Mfa.ClaimValue)
            ], authenticationScheme))
        };
        var controller = new SampleIdentityManagementController { ControllerContext = new ControllerContext { HttpContext = http } };
        http.RequestServices.GetRequiredService<IUserStore<SampleUser>>().Should().BeSameAs(store);

        return new(controller, user, signInManager);
    }

    private static void AssertValidationProblem400Metadata(Type controllerType, string methodName)
    {
        var method = controllerType.GetMethod(methodName);
        method.Should().NotBeNull();
        method!.GetCustomAttributes<ProducesResponseTypeAttribute>().Should().Contain(attr =>
            attr.StatusCode == StatusCodes.Status400BadRequest && attr.Type == typeof(ValidationProblemDetails));
    }
}
