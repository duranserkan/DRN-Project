using System.Diagnostics;
using System.Net;
using System.Text.Encodings.Web;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Auth;

public class MfaAuthorizationResultHandlerTests
{
    [Theory]
    [DataInlineUnit("challenge", 7401, "authorization", 401)]
    [DataInlineUnit("forbid", 7402, "authorization", 403)]
    [DataInlineUnit("failed-mfa", 7402, "mfa_required", 403)]
    [DataInlineUnit("missing-mfa", 7402, "mfa_required", 403)]
    [DataInlineUnit("anonymous", 7401, "mfa_required", 401)]
    [DataInlineUnit("policy", 7403, "policy_exemption", 200)]
    [DataInlineUnit("policy-completed", 0, "", 200)]
    [DataInlineUnit("scheme", 7403, "scheme_exemption", 200)]
    [DataInlineUnit("unselected", 7402, "mfa_required", 403)]
    [DataInlineUnit("policy-denial", 7402, "authorization", 403)]
    [DataInlineUnit("completed", 0, "", 200)]
    [DataInlineUnit("disabled", 0, "", 200)]
    public async Task Audit_Should_Describe_Actual_Decision_Without_Sensitive_Data(
        DrnTestContextUnit context, string scenario, int eventId, string reason, int status)
    {
        using var activity = new Activity("audit-test").SetIdFormat(ActivityIdFormat.W3C).Start();
        var logger = new AuditLogger();
        using var appSettings = SettingsProvider.Development();
        var scopedLog = new ScopedLog(appSettings);
        context.ServiceCollection.AddSingleton<IScopedLog>(scopedLog);
        context.ServiceCollection.AddSingleton<ILogger<MfaEnforcingAuthorizationMiddlewareResultHandler>>(logger);
        context.ServiceCollection.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
        var user = scenario == "anonymous" ? new ClaimsPrincipal(new ClaimsIdentity()) : Principal("Test", "user-1");
        ((ClaimsIdentity)user.Identity!).AddClaim(new Claim("token", "secret-token"));
        if (scenario is "completed" or "policy-completed")
            ((ClaimsIdentity)user.Identity!).AddClaim(new Claim("amr", "mfa"));
        var http = new DefaultHttpContext
        {
            RequestServices = context.BuildServiceProvider(), User = user, TraceIdentifier = "request-correlation",
            Request =
            {
                QueryString = new QueryString("?code=secret-code")
            }
        };
        var policy = scenario is "policy" or "policy-denial" or "policy-completed"
            ? new AuthorizationPolicyBuilder("Test").AddRequirements(new MfaExemptRequirement()).Build()
            : new AuthorizationPolicyBuilder("Test").RequireAuthenticatedUser().Build();
        if (scenario == "scheme")
            MfaPolicyProof.SetSelected(http, [new("Test", "Test", user)]);
        if (scenario == "unselected")
            MfaPolicyProof.SetSelected(http, [new("Other", "Other", user)]);
        var options = scenario == "disabled" ? new AuthorizationOptions { DefaultPolicy = policy } : EnforcedOptions();
        var handler = new MfaEnforcingAuthorizationMiddlewareResultHandler(Options.Create(options), exemptionOptions: Exemptions("Test"));
        var result = scenario switch
        {
            "challenge" => PolicyAuthorizationResult.Challenge(),
            "forbid" or "policy-denial" => PolicyAuthorizationResult.Forbid(),
            _ => PolicyAuthorizationResult.Success()
        };
        if (scenario == "failed-mfa")
        {
            var evaluation = new AuthorizationHandlerContext([new MfaRequirement()], user, http);
            await new RequireMfaHandler().HandleAsync(evaluation);
            var evaluated = new DefaultAuthorizationEvaluator().Evaluate(evaluation);
            evaluated.Succeeded.Should().BeFalse();
            result = PolicyAuthorizationResult.Forbid(evaluated.Failure);
        }
        var nextCalled = false;

        await handler.HandleAsync(_ => { nextCalled = true; return Task.CompletedTask; }, http, policy, result);

        http.Response.StatusCode.Should().Be(status);
        nextCalled.Should().Be(status == 200);
        if (eventId == 0)
        {
            logger.Events.Should().BeEmpty();
            scopedLog.Event.Should().BeNull();
            scopedLog.GetLogs().Should().NotContainKey("IdentityAuditUserId");
            return;
        }

        var logged = logger.Events.Should().ContainSingle().Which;
        logged.Id.Id.Should().Be(eventId);
        logged.Id.Name.Should().Be(status == 401 ? "MfaAuthorizationChallenge"
            : status == 403 ? "MfaAuthorizationForbid" : "MfaAuthorizationExemption");
        logged.Level.Should().Be(LogLevel.Information);
        logged.Fields.Keys.Should().BeEquivalentTo("EventOutcome", "EventReason", "UserId", "Scheme", "Policy",
            "TraceId", "CorrelationId", "{OriginalFormat}");
        logged.Fields["UserId"].Should().Be(scenario == "anonymous" ? null : "user-1");
        if (scenario == "anonymous")
            scopedLog.GetLogs().Should().NotContainKey("IdentityAuditUserId");
        else
            scopedLog.GetLogs()["IdentityAuditUserId"].Should().Be("user-1");
        logged.Fields["Scheme"].Should().Be(user.Identity!.AuthenticationType);
        logged.Fields["Policy"].Should().BeNull();
        logged.Fields["EventReason"].Should().Be(reason);
        logged.Fields["EventOutcome"].Should().Be(status == 401 ? "challenge" : status == 403 ? "forbid" : "exemption");
        logged.Fields["TraceId"].Should().Be(activity.TraceId.ToString());
        logged.Fields["CorrelationId"].Should().Be(scopedLog.CorrelationId);
        string.Join(" ", logged.Fields.Values).Should().NotContain("secret-");
        scopedLog.EventId.Should().Be(eventId);
        scopedLog.EventName.Should().Be(logged.Id.Name);
        scopedLog.EventOutcome.Should().Be((string)logged.Fields["EventOutcome"]!);
        scopedLog.EventReason.Should().Be(reason);
        scopedLog.TraceId.Should().Be(activity.TraceId.ToString());
        scopedLog.Event!.ToString().Should().NotContain("secret-");
    }

    [Theory]
    [DataInlineUnit("account-1", true)]
    [DataInlineUnit("account-2", false)]
    public async Task Mfa_Scope_Should_Use_Only_An_Agreed_Account_Even_Without_An_Audit_Logger(string otherId, bool agreed)
    {
        var claims = new AuthenticationClaimConfig { Subject = new("uid") };
        var user = new ScopedUser(claims);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton<IScopedUser>(user);
        services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext
        {
            RequestServices = provider,
            User = new ClaimsPrincipal([
                new ClaimsIdentity([new Claim("uid", "untrusted")]),
                new ClaimsIdentity([new Claim("uid", "account-1")], "Test"),
                new ClaimsIdentity([new Claim("uid", otherId)], "Other")
            ])
        };
        http.Features.Set<IScopedLog>(log);
        var options = EnforcedOptions();
        var handler = new MfaEnforcingAuthorizationMiddlewareResultHandler(Options.Create(options), claims);

        await handler.HandleAsync(_ => Task.CompletedTask, http, options.DefaultPolicy, PolicyAuthorizationResult.Forbid());

        user.Id.Should().Be("account-1");
        if (agreed)
            log.GetLogs()["IdentityAuditUserId"].Should().Be("account-1");
        else
            log.GetLogs().Should().NotContainKey("IdentityAuditUserId");
        log.ToString().Should().NotContain("untrusted");
    }

    [Theory]
    [DataInlineUnit("scope")]
    [DataInlineUnit("logger")]
    [DataInlineUnit("abort")]
    public async Task Audit_Should_Isolate_Capture_Failures_And_Respect_Request_Cancellation(DrnTestContextUnit context, string failure)
    {
        var scope = Substitute.For<IScopedLog>();
        var logger = new AuditLogger();
        if (failure == "scope")
            scope.WithEvent(Arg.Any<ScopeEvent>()).Returns(_ => throw new InvalidOperationException());
        if (failure == "abort")
            scope.WithEvent(Arg.Any<ScopeEvent>()).Returns(_ => throw new OperationCanceledException());
        context.ServiceCollection.AddSingleton(scope);
        context.ServiceCollection.AddSingleton<ILogger<MfaEnforcingAuthorizationMiddlewareResultHandler>>(_ =>
            failure == "logger" ? throw new InvalidOperationException() : logger);
        context.ServiceCollection.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
        var http = new DefaultHttpContext { RequestServices = context.BuildServiceProvider() };
        var options = EnforcedOptions();
        var handler = new MfaEnforcingAuthorizationMiddlewareResultHandler(Options.Create(options));
        Func<Task> handle = () => handler.HandleAsync(_ => Task.CompletedTask, http, options.DefaultPolicy, PolicyAuthorizationResult.Forbid());

        if (failure == "abort")
        {
            http.RequestAborted = new CancellationToken(true);
            await handle.Should().ThrowAsync<OperationCanceledException>();
            return;
        }

        await handle();

        http.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        scope.Received(1).WithEvent(Arg.Is<ScopeEvent>(item => item.Outcome == "forbid"));
        scope.Received(1).Add("IdentityAuditCaptureUnavailable", true);
        scope.Received(1).AddWarning(Arg.Any<string>());
        if (failure == "scope") logger.Events.Should().ContainSingle();
    }

    [Theory]
    [DataInlineUnit]
    public async Task Failed_Authorization_Should_Be_Delegated_And_Audited_Without_A_TraceId(DrnTestContextUnit context)
    {
        var previous = Activity.Current;
        try
        {
            Activity.Current = null;
            var logger = new AuditLogger();
            using var appSettings = SettingsProvider.Development();
            var scopedLog = new ScopedLog(appSettings);
            context.ServiceCollection.AddSingleton<IScopedLog>(scopedLog);
            context.ServiceCollection.AddSingleton<ILogger<MfaEnforcingAuthorizationMiddlewareResultHandler>>(logger);
            context.ServiceCollection.AddAuthentication("Test")
                .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
            var http = new DefaultHttpContext
            {
                RequestServices = context.BuildServiceProvider(), TraceIdentifier = "http-request"
            };
            var options = EnforcedOptions();
            var handler = new MfaEnforcingAuthorizationMiddlewareResultHandler(Options.Create(options));

            await handler.HandleAsync(_ => Task.CompletedTask, http, options.DefaultPolicy, PolicyAuthorizationResult.Forbid());

            http.Response.StatusCode.Should().Be((int)HttpStatusCode.Forbidden);
            var logged = logger.Events.Should().ContainSingle().Which;
            logged.Fields["TraceId"].Should().BeNull();
            logged.Fields["CorrelationId"].Should().Be(scopedLog.CorrelationId);
            scopedLog.GetLogs().Should().NotContainKey("TraceId");
        }
        finally
        {
            Activity.Current = previous;
        }
    }

    [Theory]
    [DataInlineUnit]
    public async Task Disabled_Mfa_Should_Continue_Without_Additional_Enforcement(DrnTestContextUnit context)
    {
        var options = new AuthorizationOptions
        {
            DefaultPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()
        };
        var handler = new MfaEnforcingAuthorizationMiddlewareResultHandler(Options.Create(options));
        var nextInvoked = false;
        var http = new DefaultHttpContext { RequestServices = context.BuildServiceProvider() };

        await handler.HandleAsync(_ => { nextInvoked = true; return Task.CompletedTask; }, http,
            options.DefaultPolicy, PolicyAuthorizationResult.Success());

        nextInvoked.Should().BeTrue();
    }

    [Theory]
    [DataInlineUnit("user-1", true)]
    [DataInlineUnit("different-user", false)]
    public async Task Transformed_Identity_Should_Match_The_Exemption_Account(
        DrnTestContextUnit context, string subject, bool expectedSuccess)
    {
        const string scheme = "CustomApiKey";
        context.ServiceCollection.AddAuthentication(scheme)
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(scheme, _ => { });
        var exempt = Principal(scheme, "user-1");
        var scopedUser = ScopedUser.FromClaimsPrincipal(exempt);
        scopedUser.SetExemption(scheme, exempt);
        ScopeContext.InitializeForTest(context, scopedUser: scopedUser);
        var transformed = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, subject), new Claim("transformed", "true")
        ], scheme));
        var http = new DefaultHttpContext { RequestServices = ScopeContext.Services, User = transformed };
        MfaPolicyProof.SetSelected(http, [new(scheme, scheme, exempt)]);
        var policy = new AuthorizationPolicyBuilder(scheme).RequireAuthenticatedUser().Build();
        var handler = new MfaEnforcingAuthorizationMiddlewareResultHandler(
            Options.Create(EnforcedOptions()), exemptionOptions: Exemptions(scheme));
        var nextInvoked = false;

        await handler.HandleAsync(_ => { nextInvoked = true; return Task.CompletedTask; }, http, policy,
            PolicyAuthorizationResult.Success());

        nextInvoked.Should().Be(expectedSuccess);
        http.Response.StatusCode.Should().Be(expectedSuccess ? (int)HttpStatusCode.OK : (int)HttpStatusCode.Forbidden);
    }

    [Theory]
    [DataInlineUnit]
    public async Task Default_Scheme_Should_Work_Without_Explicit_Authenticate_Scheme(DrnTestContextUnit context)
    {
        const string scheme = "CustomApiKey";
        context.ServiceCollection.AddAuthentication(scheme)
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(scheme, _ => { });
        var principal = Principal(scheme, "user-1");
        var scopedUser = ScopedUser.FromClaimsPrincipal(principal);
        scopedUser.SetExemption(scheme, principal);
        ScopeContext.InitializeForTest(context, scopedUser: scopedUser);
        var http = new DefaultHttpContext { RequestServices = ScopeContext.Services, User = principal };
        MfaPolicyProof.SetSelected(http, [new(scheme, scheme, principal)]);
        var policy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
        var handler = new MfaEnforcingAuthorizationMiddlewareResultHandler(
            Options.Create(EnforcedOptions()), exemptionOptions: Exemptions(scheme));
        var nextInvoked = false;

        await handler.HandleAsync(_ => { nextInvoked = true; return Task.CompletedTask; }, http, policy,
            PolicyAuthorizationResult.Success());

        nextInvoked.Should().BeTrue();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Standalone_Host_With_Unavailable_Logging_Should_Handle_Mfa_Forbid(bool throws)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        if (throws)
            services.AddSingleton<ILogger<MfaEnforcingAuthorizationMiddlewareResultHandler>>(_ => throw new InvalidOperationException());
        services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
        await using var provider = services.BuildServiceProvider();
        provider.GetService<IScopedLog>().Should().BeNull();
        if (!throws)
            provider.GetService<ILogger<MfaEnforcingAuthorizationMiddlewareResultHandler>>().Should().BeNull();
        var http = new DefaultHttpContext { RequestServices = provider, User = Principal("Test", "user-1") };
        var policy = new AuthorizationPolicyBuilder("Test").RequireAuthenticatedUser().Build();
        var handler = new MfaEnforcingAuthorizationMiddlewareResultHandler(Options.Create(EnforcedOptions()));
        var nextInvoked = false;

        await handler.HandleAsync(_ => { nextInvoked = true; return Task.CompletedTask; }, http, policy,
            PolicyAuthorizationResult.Success());

        nextInvoked.Should().BeFalse();
        http.Response.StatusCode.Should().Be((int)HttpStatusCode.Forbidden);
    }

    [Theory]
    [DataInlineUnit("failed-mfa", true)]
    [DataInlineUnit("failed-mfa", false)]
    [DataInlineUnit("missing-mfa", true)]
    [DataInlineUnit("missing-mfa", false)]
    public async Task MfaChallengeHandler_Should_Intercept_Mfa_Forbid_When_Handled(
        string scenario, bool handledByChallengeHandler)
    {
        PolicyAuthorizationResult? intercepted = null;
        var challengeHandler = Substitute.For<IMfaChallengeHandler>();
        challengeHandler.TryHandleChallengeAsync(Arg.Any<HttpContext>(), Arg.Any<AuthorizationPolicy>(), Arg.Any<PolicyAuthorizationResult>())
            .Returns(call =>
            {
                intercepted = call.Arg<PolicyAuthorizationResult>();
                if (handledByChallengeHandler)
                    call.Arg<HttpContext>().Response.StatusCode = StatusCodes.Status302Found;
                return Task.FromResult(handledByChallengeHandler);
            });
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(challengeHandler);
        services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
        await using var provider = services.BuildServiceProvider();
        var user = Principal("Test", "user-1");
        var http = new DefaultHttpContext { RequestServices = provider, User = user };
        var policy = new AuthorizationPolicyBuilder("Test").RequireAuthenticatedUser().Build();
        var handler = new MfaEnforcingAuthorizationMiddlewareResultHandler(Options.Create(EnforcedOptions()));

        var result = PolicyAuthorizationResult.Success();
        if (scenario == "failed-mfa")
        {
            var evaluation = new AuthorizationHandlerContext([new MfaRequirement()], user, http);
            await new RequireMfaHandler().HandleAsync(evaluation);
            var evaluated = new DefaultAuthorizationEvaluator().Evaluate(evaluation);
            evaluated.Succeeded.Should().BeFalse();
            result = PolicyAuthorizationResult.Forbid(evaluated.Failure);
        }

        var nextInvoked = false;
        await handler.HandleAsync(_ => { nextInvoked = true; return Task.CompletedTask; }, http, policy, result);

        nextInvoked.Should().BeFalse();
        await challengeHandler.Received(1).TryHandleChallengeAsync(http, policy, Arg.Any<PolicyAuthorizationResult>());
        intercepted!.Forbidden.Should().BeTrue();
        if (scenario == "failed-mfa")
        {
            intercepted.Should().BeSameAs(result);
            intercepted.AuthorizationFailure!.FailedRequirements.Should().ContainSingle().Which.Should().BeOfType<MfaRequirement>();
        }
        else
        {
            intercepted.Should().NotBeSameAs(result);
            intercepted.AuthorizationFailure.Should().BeNull();
        }
        http.Response.StatusCode.Should().Be(handledByChallengeHandler ? StatusCodes.Status302Found : StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task MfaChallengeHandler_Should_Not_Intercept_Combined_Authorization_And_Mfa_Failure()
    {
        var challengeHandler = Substitute.For<IMfaChallengeHandler>();
        var logger = new AuditLogger();
        using var appSettings = SettingsProvider.Development();
        var scopedLog = new ScopedLog(appSettings);
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(challengeHandler);
        services.AddSingleton<IScopedLog>(scopedLog);
        services.AddSingleton<ILogger<MfaEnforcingAuthorizationMiddlewareResultHandler>>(logger);
        services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
        await using var provider = services.BuildServiceProvider();
        var user = Principal("Test", "user-1");
        var http = new DefaultHttpContext { RequestServices = provider, User = user };
        var policy = new AuthorizationPolicyBuilder("Test").RequireRole("Admin").AddRequirements(new MfaRequirement()).Build();
        var handler = new MfaEnforcingAuthorizationMiddlewareResultHandler(Options.Create(EnforcedOptions()));

        var roleRequirement = new RolesAuthorizationRequirement(["Admin"]);
        var mfaRequirement = new MfaRequirement();
        var evaluation = new AuthorizationHandlerContext([roleRequirement, mfaRequirement], user, http);
        await roleRequirement.HandleAsync(evaluation);
        await new RequireMfaHandler().HandleAsync(evaluation);
        var evaluated = new DefaultAuthorizationEvaluator().Evaluate(evaluation);
        evaluated.Succeeded.Should().BeFalse();
        evaluated.Failure!.FailedRequirements.Should().Contain(roleRequirement).And.Contain(mfaRequirement);
        var result = PolicyAuthorizationResult.Forbid(evaluated.Failure);

        await handler.HandleAsync(_ => Task.CompletedTask, http, policy, result);

        http.Response.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        await challengeHandler.DidNotReceiveWithAnyArgs().TryHandleChallengeAsync(default!, default!, default!);
        scopedLog.EventReason.Should().Be("authorization");
        logger.Events.Should().ContainSingle().Which.Fields["EventReason"].Should().Be("authorization");
    }

    [Theory]
    [DataInlineUnit(true, false, true, StatusCodes.Status302Found, "mfa_required")]
    [DataInlineUnit(false, true, false, StatusCodes.Status403Forbidden, "authorization")]
    public async Task Combined_Role_And_Mfa_Policy_Should_Step_Up_Only_When_Role_Passes_And_Preserve_Role_Denial_After_Mfa(
        bool hasAdminRole, bool hasMfa, bool expectChallengeHandler, int expectedStatus, string expectedReason)
    {
        var challengeHandler = Substitute.For<IMfaChallengeHandler>();
        challengeHandler.TryHandleChallengeAsync(Arg.Any<HttpContext>(), Arg.Any<AuthorizationPolicy>(), Arg.Any<PolicyAuthorizationResult>())
            .Returns(call =>
            {
                call.Arg<HttpContext>().Response.StatusCode = StatusCodes.Status302Found;
                return Task.FromResult(true);
            });
        var logger = new AuditLogger();
        using var appSettings = SettingsProvider.Development();
        var scopedLog = new ScopedLog(appSettings);
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(challengeHandler);
        services.AddSingleton<IScopedLog>(scopedLog);
        services.AddSingleton<ILogger<MfaEnforcingAuthorizationMiddlewareResultHandler>>(logger);
        services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
        await using var provider = services.BuildServiceProvider();
        var user = Principal("Test", "user-1");
        if (hasAdminRole)
            ((ClaimsIdentity)user.Identity!).AddClaim(new Claim(ClaimTypes.Role, "Admin"));
        if (hasMfa)
            ((ClaimsIdentity)user.Identity!).AddClaim(new Claim("amr", "mfa"));
        var http = new DefaultHttpContext { RequestServices = provider, User = user };
        var roleRequirement = new RolesAuthorizationRequirement(["Admin"]);
        var mfaRequirement = new MfaRequirement();
        var policy = new AuthorizationPolicyBuilder("Test").AddRequirements(roleRequirement, mfaRequirement).Build();
        var handler = new MfaEnforcingAuthorizationMiddlewareResultHandler(Options.Create(EnforcedOptions()));

        var evaluation = new AuthorizationHandlerContext([roleRequirement, mfaRequirement], user, http);
        await roleRequirement.HandleAsync(evaluation);
        await new RequireMfaHandler().HandleAsync(evaluation);
        var evaluated = new DefaultAuthorizationEvaluator().Evaluate(evaluation);
        evaluated.Succeeded.Should().BeFalse();
        var result = PolicyAuthorizationResult.Forbid(evaluated.Failure);

        await handler.HandleAsync(_ => Task.CompletedTask, http, policy, result);

        http.Response.StatusCode.Should().Be(expectedStatus);
        await challengeHandler.Received(expectChallengeHandler ? 1 : 0)
            .TryHandleChallengeAsync(http, policy, Arg.Any<PolicyAuthorizationResult>());
        scopedLog.EventReason.Should().Be(expectedReason);
        logger.Events.Should().ContainSingle().Which.Fields["EventReason"].Should().Be(expectedReason);
    }

    [Theory]
    [DataInlineUnit(true, "none", null)]
    [DataInlineUnit(true, "no-auth-metadata", null)]
    [DataInlineUnit(true, "bare-authorize", null)]
    [DataInlineUnit(true, "named-policies", "Admin,Audit")]
    [DataInlineUnit(false, "bare-authorize", null)]
    [DataInlineUnit(false, "named-policies", "Admin,Audit")]
    public async Task Audit_Should_Log_Primary_Authenticated_Scheme_And_Null_Policy_When_Empty(
        bool registerScopedUser, string endpointKind, string? expectedPolicy)
    {
        var logger = new AuditLogger();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton<ILogger<MfaEnforcingAuthorizationMiddlewareResultHandler>>(logger);
        if (registerScopedUser)
            services.AddSingleton<IScopedUser>(new ScopedUser());
        services.AddAuthentication("Test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
        await using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext
        {
            RequestServices = provider,
            User = new ClaimsPrincipal([
                new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "untrusted")]),
                new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user-1")], "Test")
            ])
        };
        Endpoint? endpoint = endpointKind switch
        {
            "none" => null,
            "no-auth-metadata" => new Endpoint(null, EndpointMetadataCollection.Empty, "plain"),
            "bare-authorize" => new Endpoint(null,
                new EndpointMetadataCollection(new AuthorizeAttribute(), new AuthorizeAttribute { Policy = " " }), "bare"),
            "named-policies" => new Endpoint(null,
                new EndpointMetadataCollection(new AuthorizeAttribute("Admin"), new AuthorizeAttribute("Audit")), "named"),
            _ => throw new ArgumentOutOfRangeException(nameof(endpointKind), endpointKind, null)
        };
        if (endpoint != null)
            http.SetEndpoint(endpoint);
        var options = EnforcedOptions();
        var handler = new MfaEnforcingAuthorizationMiddlewareResultHandler(Options.Create(options));

        await handler.HandleAsync(_ => Task.CompletedTask, http, options.DefaultPolicy, PolicyAuthorizationResult.Forbid());

        var logged = logger.Events.Should().ContainSingle().Which;
        logged.Fields["UserId"].Should().Be("user-1");
        logged.Fields["Scheme"].Should().Be("Test");
        logged.Fields["Policy"].Should().Be(expectedPolicy);
    }

    private static ClaimsPrincipal Principal(string scheme, string subject) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, subject)], scheme));

    private static AuthorizationOptions EnforcedOptions() => new()
    {
        DefaultPolicy = new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build()
    };

    private static MfaExemptionOptions Exemptions(string scheme)
    {
        var options = new MfaExemptionOptions();
        options.MapFromConfig(new MfaExemptionConfig { ExemptAuthSchemes = [scheme] });
        return options;
    }

    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }

    private sealed class AuditLogger : ILogger<MfaEnforcingAuthorizationMiddlewareResultHandler>
    {
        internal List<(LogLevel Level, EventId Id, Dictionary<string, object?> Fields)> Events { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Events.Add((logLevel, eventId, ((IEnumerable<KeyValuePair<string, object?>>)state!).ToDictionary(pair => pair.Key, pair => pair.Value)));
    }
}
