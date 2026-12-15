using System.Net;
using System.Text.Json;
using System.Threading.RateLimiting;
using DRN.Framework.Hosting.Controllers;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.DrnProgram.Configurators;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Hosting.RateLimiting;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Extensions;
using DRN.Framework.Utils.Logging.Diagnostics;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.RateLimiting;
using Sample.Hosted.Controllers.Diagnostics;
using Sample.Hosted.Controllers.User;
using Sample.Hosted.Pages.User;
using Sample.Hosted.Helpers;

namespace DRN.Test.Unit.Tests.Framework.Hosting.RateLimiting;

public class RateLimitRuleTests
{
    private readonly record struct RateLimitFeatures<T>(T DrnRateLimit);
    private sealed class RateLimitSettings<T>(T options)
    {
        public RateLimitFeatures<T> DrnAppFeatures { get; } = new(options);
    }

    private static AppSettings CreateRateLimitSettings<T>(T options) =>
        SettingsProvider.Development(new RateLimitSettings<T>(options));

    [Theory]
    [DataInlineUnit]
    public void Framework_Rules_Should_Register_Through_Rule_Base_Classes(DrnTestContextUnit context)
    {
        context.ServiceCollection.AddSingleton(new DrnAppFeatures());
        context.ServiceCollection.AddServicesWithAttributes(typeof(DefaultPreAuthRateLimitRule).Assembly);

        var rules = context.GetServices<ISingletonRateLimitRule>().ToArray();

        rules.Should().ContainSingle(rule => rule is DefaultPreAuthRateLimitRule);
        rules.Should().ContainSingle(rule => rule is IdentityRateLimitRule);
        rules.Should().ContainSingle(rule => rule is DefaultPostAuthRateLimitRule);
        context.GetServices<IScopedRateLimitRule>().Should().ContainSingle(rule => rule is ClientErrorRateLimitRule);
    }

    [Fact]
    public void Identity_Posts_Should_Share_The_Configured_Quota_Across_Api_And_Razor_Per_Ip()
    {
        using var settings = CreateRateLimitSettings(new DrnRateLimitOptions { IdentityPermitLimit = 2 });
        using var provider = new ServiceCollection()
            .AddSingleton<ISingletonRateLimitRule>(new IdentityRateLimitRule(settings.Features))
            .AddSingleton<RateLimitRuleRegistry>().BuildServiceProvider();
        using var limiter = DrnRateLimitConfigurator.CreatePreAuthRateLimiter(provider);
        var api = typeof(SampleIdentityLoginController);
        var page = typeof(LoginModel);
        var client = IPAddress.Loopback;

        Accepted(api, client, HttpMethods.Post).Should().BeTrue();
        Accepted(page, client, HttpMethods.Post).Should().BeTrue();
        Accepted(api, client, HttpMethods.Post).Should().BeFalse();
        Accepted(page, client, HttpMethods.Post).Should().BeFalse();
        Accepted(page, client, HttpMethods.Get).Should().BeTrue();
        Accepted(typeof(ClientErrorController), client, HttpMethods.Post).Should().BeTrue();
        Accepted(api, IPAddress.Parse("192.0.2.1"), HttpMethods.Post).Should().BeTrue();

        bool Accepted(Type target, IPAddress address, string method)
        {
            var http = new DefaultHttpContext { RequestServices = provider };
            http.Request.Method = method;
            http.Connection.RemoteIpAddress = address;
            var metadata = target.GetCustomAttributes(typeof(IdentityRequestAttribute), inherit: true);
            http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(metadata), target.Name));
            using var lease = limiter.AttemptAcquire(http);
            return lease.IsAcquired;
        }
    }

    [Fact]
    public void Identity_Rule_Should_Use_Configured_Sliding_Window_Defaults()
    {
        new DrnRateLimitOptions().IdentityPermitLimit.Should().Be(20);
        using var settings = CreateRateLimitSettings(new DrnRateLimitOptions { IdentityPermitLimit = 2 });
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new IdentityRequestAttribute()), "identity"));

        var result = new IdentityRateLimitRule(settings.Features).EvaluatePreAuth(context);

        result.Should().NotBeNull();
        var partition = result.GetValueOrDefault().Partition;
        using var limiter = (SlidingWindowRateLimiter)partition.Factory(partition.PartitionKey);
        limiter.ReplenishmentPeriod.Should().Be(TimeSpan.FromSeconds(10));
        limiter.IsAutoReplenishing.Should().BeFalse();
        using var accepted = limiter.AttemptAcquire(2);
        using var rejected = limiter.AttemptAcquire();
        accepted.IsAcquired.Should().BeTrue();
        rejected.IsAcquired.Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit(0)]
    [DataInlineUnit(-1)]
    public void Identity_Rate_Limit_Settings_Should_Reject_Nonpositive_Permit_Limit(int permitLimit)
    {
        var createSettings = () => CreateRateLimitSettings(new DrnRateLimitOptions { IdentityPermitLimit = permitLimit });

        createSettings.Should().Throw<ConfigurationException>().WithMessage($"*{nameof(DrnRateLimitOptions.IdentityPermitLimit)}*");
    }

    [Theory]
    [DataInlineUnit(typeof(ClientErrorController), "user-1")]
    [DataInlineUnit(typeof(AlternateClientErrorController), "user-1")]
    [DataInlineUnit(typeof(ControllerBase), null)]
    public void Client_Error_Rule_Should_Select_The_User_Partition_For_Derived_Controllers(Type controllerType, string? expectedPartition)
    {
        var user = Substitute.For<IScopedUser>();
        user.Authenticated.Returns(true);
        user.Id.Returns("user-1");
        var context = new DefaultHttpContext();
        var action = new ControllerActionDescriptor { ControllerTypeInfo = controllerType.GetTypeInfo() };
        context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(action), controllerType.Name));

        var result = new ClientErrorRateLimitRule(user, new DrnAppFeatures()).EvaluatePostAuth(context);

        var partition = result?.PartitionKey;
        partition.Should().Be(expectedPartition);
    }

    [Fact]
    public void Client_Error_Rule_Should_Use_The_Configured_Quota_And_Window()
    {
        using var settings = CreateRateLimitSettings(new DrnRateLimitOptions
        {
            ClientErrorPermitLimit = 3, ClientErrorWindowSeconds = 30
        });
        var user = Substitute.For<IScopedUser>();
        user.Authenticated.Returns(true);
        user.Id.Returns("user-1");
        var context = new DefaultHttpContext();
        var action = new ControllerActionDescriptor { ControllerTypeInfo = typeof(ClientErrorController).GetTypeInfo() };
        context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(action), nameof(ClientErrorController)));

        var result = new ClientErrorRateLimitRule(user, settings.Features).EvaluatePostAuth(context);

        result.Should().NotBeNull();
        var partition = result.GetValueOrDefault().Partition;
        using var limiter = (SlidingWindowRateLimiter)partition.Factory(partition.PartitionKey);
        limiter.ReplenishmentPeriod.Should().Be(TimeSpan.FromSeconds(5));
        using var accepted = limiter.AttemptAcquire(3);
        using var rejected = limiter.AttemptAcquire();
        accepted.IsAcquired.Should().BeTrue();
        rejected.IsAcquired.Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit(0, 60, nameof(DrnRateLimitOptions.ClientErrorPermitLimit))]
    [DataInlineUnit(5, 0, nameof(DrnRateLimitOptions.ClientErrorWindowSeconds))]
    public void Client_Error_Rate_Limit_Settings_Should_Reject_Nonpositive_Values(int permitLimit, int windowSeconds, string setting)
    {
        var createSettings = () => CreateRateLimitSettings(new DrnRateLimitOptions
        {
            ClientErrorPermitLimit = permitLimit,
            ClientErrorWindowSeconds = windowSeconds
        });

        createSettings.Should().Throw<ConfigurationException>().WithMessage($"*{setting}*");
    }

    [Fact]
    public void Default_Rules_Should_Run_After_Application_Rules()
    {
        var features = new DrnAppFeatures();

        new DefaultPreAuthRateLimitRule(features).Order.Should().Be(int.MaxValue);
        new DefaultPostAuthRateLimitRule(features).Order.Should().Be(int.MaxValue);
    }

    [Fact]
    public void TokenBucket_Result_Should_Compose_By_Default()
    {
        var result = RateLimitRuleResult.TokenBucket("tenant:alpha", _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = 10,
            ReplenishmentPeriod = TimeSpan.FromSeconds(60),
            TokensPerPeriod = 10,
            QueueLimit = 0,
            AutoReplenishment = true
        });

        result.PartitionKey.Should().Be("tenant:alpha");
        result.Action.Should().Be(RateLimitRuleAction.Limit);
        result.StopRemainingRules.Should().BeFalse();
    }

    [Fact]
    public void Allow_Result_Should_Stop_Remaining_Rules()
    {
        var result = RateLimitRuleResult.AllowRequest("health");

        result.Action.Should().Be(RateLimitRuleAction.Allow);
        result.StopRemainingRules.Should().BeTrue();
    }

    [Fact]
    public async Task Deny_Result_Should_Reject_And_Stop_Remaining_Rules()
    {
        var result = RateLimitRuleResult.DenyRequest("blocked", TimeSpan.FromSeconds(10));
        await using var limiter = result.Partition.Factory(result.Partition.PartitionKey);

        using var lease = await limiter.AcquireAsync();

        result.Action.Should().Be(RateLimitRuleAction.Deny);
        result.StopRemainingRules.Should().BeTrue();
        lease.IsAcquired.Should().BeFalse();
        lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter).Should().BeTrue();
        retryAfter.Should().Be(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void Default_PostAuth_Rule_Should_Partition_By_Authenticated_User_Id()
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "user-1"), new Claim(ClaimTypes.Name, "alice")],
                authenticationType: "Test"))
        };

        var result = new DefaultPostAuthRateLimitRule(new DrnAppFeatures()).EvaluatePostAuth(context);

        result.Should().NotBeNull();
        result.Value.PartitionKey.Should().Be("user:Test:user-1");
    }

    [Fact]
    public void Default_PostAuth_Rule_Should_Use_Exact_Canonical_Subject_And_Reject_Conflicting_Aliases()
    {
        var identity = new ClaimsIdentity([
            new Claim("SUB", "user"), new Claim(AuthClaimTypes.Subject, "user")
        ], "oidc");
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        var rule = new DefaultPostAuthRateLimitRule(new DrnAppFeatures());

        rule.EvaluatePostAuth(context)!.Value.PartitionKey.Should().Be("user:oidc:user");

        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, "conflict"));
        rule.EvaluatePostAuth(context)!.Value.PartitionKey.Should().Be("ip:127.0.0.1");
    }

    [Fact]
    public void Default_PostAuth_Rule_Should_Not_Partition_By_Mutable_User_Name()
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.Name, "alice@example.test")],
                authenticationType: "Test"))
        };
        context.Connection.RemoteIpAddress = IPAddress.Parse("127.0.0.1");

        var result = new DefaultPostAuthRateLimitRule(new DrnAppFeatures()).EvaluatePostAuth(context);

        result.Should().NotBeNull();
        result.Value.PartitionKey.Should().Be("ip:127.0.0.1");
    }

    [Theory]
    [DataInlineUnit("agreeing", "user:SchemeA:user-1")]
    [DataInlineUnit("conflicting-subject", "ip:127.0.0.1")]
    [DataInlineUnit("conflicting-issuer", "ip:127.0.0.1")]
    [DataInlineUnit("missing-secondary-subject", "ip:127.0.0.1")]
    [DataInlineUnit("unauthenticated-leading", "user:SchemeB:user-1")]
    public void Default_PostAuth_Rule_Should_Require_Unambiguous_Single_Account_Across_Identities(
        string scenario, string expectedPartitionKey)
    {
        var principal = scenario switch
        {
            "agreeing" => new ClaimsPrincipal([
                new ClaimsIdentity([new Claim(AuthClaimTypes.Subject, "user-1", ClaimValueTypes.String, "issuer")], "SchemeA"),
                new ClaimsIdentity([new Claim(AuthClaimTypes.Subject, "user-1", ClaimValueTypes.String, "issuer")], "SchemeB")
            ]),
            "conflicting-subject" => new ClaimsPrincipal([
                new ClaimsIdentity([new Claim(AuthClaimTypes.Subject, "user-1", ClaimValueTypes.String, "issuer")], "SchemeA"),
                new ClaimsIdentity([new Claim(AuthClaimTypes.Subject, "user-2", ClaimValueTypes.String, "issuer")], "SchemeB")
            ]),
            "conflicting-issuer" => new ClaimsPrincipal([
                new ClaimsIdentity([new Claim(AuthClaimTypes.Subject, "user-1", ClaimValueTypes.String, "issuer")], "SchemeA"),
                new ClaimsIdentity([new Claim(AuthClaimTypes.Subject, "user-1", ClaimValueTypes.String, "other-issuer")], "SchemeB")
            ]),
            "missing-secondary-subject" => new ClaimsPrincipal([
                new ClaimsIdentity([new Claim(AuthClaimTypes.Subject, "user-1", ClaimValueTypes.String, "issuer")], "SchemeA"),
                new ClaimsIdentity("SchemeB")
            ]),
            "unauthenticated-leading" => new ClaimsPrincipal([
                new ClaimsIdentity([new Claim(AuthClaimTypes.Subject, "untrusted", ClaimValueTypes.String, "issuer")]),
                new ClaimsIdentity([new Claim(AuthClaimTypes.Subject, "user-1", ClaimValueTypes.String, "issuer")], "SchemeB")
            ]),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null)
        };
        var context = new DefaultHttpContext { User = principal };
        context.Connection.RemoteIpAddress = IPAddress.Loopback;

        var result = new DefaultPostAuthRateLimitRule(new DrnAppFeatures()).EvaluatePostAuth(context);

        result.Should().NotBeNull();
        result.Value.PartitionKey.Should().Be(expectedPartitionKey);
    }

    [Theory]
    [DataInlineUnit("user-1", "user:SchemeA:user-1")]
    [DataInlineUnit("user-2", "ip:127.0.0.1")]
    public void Default_PostAuth_Rule_Should_Apply_Configured_Subject_Mapping_Across_Identities(
        string secondSubject, string expectedPartitionKey)
    {
        using var provider = new ServiceCollection()
            .AddSingleton(new AuthenticationClaimConfig { Subject = new("uid") })
            .BuildServiceProvider();
        var context = new DefaultHttpContext
        {
            RequestServices = provider,
            User = new ClaimsPrincipal([
                new ClaimsIdentity([new Claim("uid", "user-1", ClaimValueTypes.String, "issuer")], "SchemeA"),
                new ClaimsIdentity([new Claim("uid", secondSubject, ClaimValueTypes.String, "issuer")], "SchemeB")
            ])
        };
        context.Connection.RemoteIpAddress = IPAddress.Loopback;

        var result = new DefaultPostAuthRateLimitRule(new DrnAppFeatures()).EvaluatePostAuth(context);

        result.Should().NotBeNull();
        result.Value.PartitionKey.Should().Be(expectedPartitionKey);
    }

    [Theory]
    [DataInlineUnit]
    public void Scoped_Claim_Rule_Can_Extend_PostAuth_Partitioning(DrnTestContextUnit context)
    {
        var accountId = Guid.NewGuid().ToString("N");
        var tenantId = Guid.NewGuid().ToString("N");
        var claimsIdentity = new ClaimsIdentity([new Claim(AccountIdClaimType, accountId), new Claim(TenantIdClaimType, tenantId)], authenticationType: "Test");
        
        ScopeContext.InitializeForTest(context, scopedUser: ScopedUser.FromClaimsPrincipal(new ClaimsPrincipal(claimsIdentity)));
        
        Get.RateLimit.AccountPartition.Should().Be($"account:{accountId}");
        Get.RateLimit.TenantPartition.Should().Be($"tenant:{tenantId}");
        
        var result = new AccountRateLimitRule(new DrnAppFeatures()).EvaluatePostAuth(new DefaultHttpContext());
        result.Should().NotBeNull();
        result.Value.PartitionKey.Should().Be(Get.RateLimit.AccountPartition);
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("")]
    [DataInlineUnit("invalid")]
    public void Missing_Or_Invalid_Id_Claims_Should_Skip_Scoped_Partitions(DrnTestContextUnit context, string? value)
    {
        var identity = new ClaimsIdentity("Test");
        if (value != null)
        {
            identity.AddClaim(new Claim(AccountIdClaimType, value));
            identity.AddClaim(new Claim(TenantIdClaimType, value));
        }

        ScopeContext.InitializeForTest(context, scopedUser: ScopedUser.FromClaimsPrincipal(new ClaimsPrincipal(identity)));

        Get.Claim.Account.Id.Should().BeNull();
        Get.Claim.Tenant.Id.Should().BeNull();
        Get.RateLimit.AccountPartition.Should().BeNull();
        Get.RateLimit.TenantPartition.Should().BeNull();
        new AccountRateLimitRule(new DrnAppFeatures()).EvaluatePostAuth(new DefaultHttpContext()).Should().BeNull();
    }

    [Theory]
    [DataInlineUnit]
    public void ScopeContext_InitializeForTest_Should_Reset_AsyncLocal_State(DrnTestContextUnit context)
    {
        var firstUser = ScopedUser.FromClaimsPrincipal(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "first-user")],
            authenticationType: "Test")));
        var secondUser = ScopedUser.FromClaimsPrincipal(new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "second-user")],
            authenticationType: "Test")));

        ScopeContext.InitializeForTest(context, traceId: "first-trace", scopedUser: firstUser);
        ScopeContext.Data.SetParameter("leaked", "value");
        ScopeContext.InitializeForTest(context, traceId: "second-trace", scopedUser: secondUser);

        ScopeContext.TraceId.Should().Be("second-trace");
        ScopeContext.User.Id.Should().Be("second-user");
        ScopeContext.Data.Parameters.Should().NotContainKey("leaked");
    }

    [Fact]
    public void Diagnostic_Capture_Should_Protect_The_Ip_In_Both_Partition_Representations()
    {
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        log.Add("Decision", RateLimitRuleResult.DenyRequest("ip:192.0.2.1"));

        var decision = JsonSerializer.SerializeToElement(log.GetLogs()["Decision"]);
        decision.GetProperty("PartitionKey").GetString().Should().Be(DiagnosticSanitizer.Redacted);
        decision.GetProperty("Partition").GetString().Should().Be(ScopedLogConventions.IgnoredLogValue);
        log.ToString().Should().NotContain("192.0.2.1");
    }

    [Fact]
    public void Default_PreAuth_Rule_Should_Partition_By_Remote_Ip()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("127.0.0.1");

        var result = new DefaultPreAuthRateLimitRule(new DrnAppFeatures()).EvaluatePreAuth(context);

        result.Should().NotBeNull();
        result.Value.PartitionKey.Should().Be("ip:127.0.0.1");
    }

    [Fact]
    public void Phase_Specific_TokenBucket_Options_Should_Override_Shared_Defaults()
    {
        var features = new DrnAppFeatures
        {
            RateLimit = new DrnRateLimitOptions
            {
                TokenLimit = 100,
                ReplenishmentSeconds = 60,
                TokensPerPeriod = 100,
                PreAuthTokenLimit = 20,
                PreAuthReplenishmentSeconds = 10,
                PreAuthTokensPerPeriod = 20,
                PostAuthTokenLimit = 200,
                PostAuthReplenishmentSeconds = 120,
                PostAuthTokensPerPeriod = 200
            }
        };

        var preAuth = RateLimitTokenBucketOptions.CreatePreAuth(features.RateLimit);
        var postAuth = RateLimitTokenBucketOptions.CreatePostAuth(features.RateLimit);

        preAuth.TokenLimit.Should().Be(20);
        preAuth.ReplenishmentPeriod.Should().Be(TimeSpan.FromSeconds(10));
        preAuth.TokensPerPeriod.Should().Be(20);
        postAuth.TokenLimit.Should().Be(200);
        postAuth.ReplenishmentPeriod.Should().Be(TimeSpan.FromSeconds(120));
        postAuth.TokensPerPeriod.Should().Be(200);
    }

    [Fact]
    public void DrnRateLimit_Config_Key_Should_Bind_To_RateLimit_Property()
    {
        using var appSettings = CreateRateLimitSettings(new Dictionary<string, object>
        {
            [nameof(DrnRateLimitOptions.Disabled)] = true,
            [nameof(DrnRateLimitOptions.TokenLimit)] = 7,
            [nameof(DrnRateLimitOptions.ReplenishmentSeconds)] = 11,
            [nameof(DrnRateLimitOptions.TokensPerPeriod)] = 13,
            [nameof(DrnRateLimitOptions.PreAuthTokenLimit)] = 17,
            [nameof(DrnRateLimitOptions.PartitionLogMode)] = "PlainText"
        });

        appSettings.Features.RateLimit.Disabled.Should().BeTrue();
        appSettings.Features.RateLimit.TokenLimit.Should().Be(7);
        appSettings.Features.RateLimit.ReplenishmentSeconds.Should().Be(11);
        appSettings.Features.RateLimit.TokensPerPeriod.Should().Be(13);
        appSettings.Features.RateLimit.PreAuthTokenLimit.Should().Be(17);
        appSettings.Features.RateLimit.PartitionLogMode.Should().Be(RateLimitPartitionLogMode.PlainText);
    }

    [Fact]
    public void Phase_Specific_TokenBucket_Options_Should_Inherit_Shared_Settings_When_Overrides_Are_Zero()
    {
        using var appSettings = CreateRateLimitSettings(new Dictionary<string, object>
        {
            [nameof(DrnRateLimitOptions.TokenLimit)] = 20,
            [nameof(DrnRateLimitOptions.ReplenishmentSeconds)] = 30,
            [nameof(DrnRateLimitOptions.TokensPerPeriod)] = 20,
            [nameof(DrnRateLimitOptions.PreAuthTokenLimit)] = 200,
            [nameof(DrnRateLimitOptions.PreAuthReplenishmentSeconds)] = 30,
            [nameof(DrnRateLimitOptions.PreAuthTokensPerPeriod)] = 200
        });

        // Verify config binding
        var rateLimit = appSettings.Features.RateLimit;
        rateLimit.Disabled.Should().BeFalse();
        rateLimit.TokenLimit.Should().Be(20);
        rateLimit.ReplenishmentSeconds.Should().Be(30);
        rateLimit.TokensPerPeriod.Should().Be(20);
        rateLimit.PreAuthTokenLimit.Should().Be(200);
        rateLimit.PreAuthReplenishmentSeconds.Should().Be(30);
        rateLimit.PreAuthTokensPerPeriod.Should().Be(200);

        // PostAuth* defaults to 0 → inherits shared values
        rateLimit.PostAuthTokenLimit.Should().Be(0);
        rateLimit.PostAuthReplenishmentSeconds.Should().Be(0);
        rateLimit.PostAuthTokensPerPeriod.Should().Be(0);

        // Verify pre-auth token bucket uses explicit pre-auth overrides
        var preAuth = RateLimitTokenBucketOptions.CreatePreAuth(rateLimit);
        preAuth.TokenLimit.Should().Be(200);
        preAuth.ReplenishmentPeriod.Should().Be(TimeSpan.FromSeconds(30));
        preAuth.TokensPerPeriod.Should().Be(200);
        preAuth.QueueLimit.Should().Be(0);
        preAuth.AutoReplenishment.Should().BeTrue();

        // Verify post-auth token bucket inherits shared values (PostAuth* = 0)
        var postAuth = RateLimitTokenBucketOptions.CreatePostAuth(rateLimit);
        postAuth.TokenLimit.Should().Be(20);
        postAuth.ReplenishmentPeriod.Should().Be(TimeSpan.FromSeconds(30));
        postAuth.TokensPerPeriod.Should().Be(20);
        postAuth.QueueLimit.Should().Be(0);
        postAuth.AutoReplenishment.Should().BeTrue();
    }

    [Fact]
    public async Task PreAuth_Middleware_Should_Honor_DisableRateLimiting_Endpoint_Metadata()
    {
        var nextCalled = false;
        var limiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
            throw new InvalidOperationException("Rate limiter should not run for disabled endpoints."));
        var middleware = new PreAuthRateLimitingMiddleware(httpContext =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, new DrnPreAuthRateLimiter(limiter), CreateTelemetry(), new DrnAppFeatures(), CreateSecuritySettings());
        var context = new DefaultHttpContext();
        context.SetEndpoint(new Endpoint(
            httpContext => Task.CompletedTask,
            new EndpointMetadataCollection(new DisableRateLimitingAttribute()),
            "rate-limit-disabled"));

        await middleware.InvokeAsync(context, Substitute.For<IScopedLog>());

        nextCalled.Should().BeTrue();
    }

    [Fact]
    public async Task PreAuth_Middleware_Should_Run_For_EnableRateLimiting_Endpoint_Metadata()
    {
        var limiterCalled = false;
        var nextCalled = false;
        var limiter = PartitionedRateLimiter.Create<HttpContext, string>(_ =>
        {
            limiterCalled = true;
            return RateLimitPartition.GetNoLimiter("enabled");
        });
        var middleware = new PreAuthRateLimitingMiddleware(httpContext =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, new DrnPreAuthRateLimiter(limiter), CreateTelemetry(), new DrnAppFeatures(), CreateSecuritySettings());
        var context = new DefaultHttpContext();
        context.SetEndpoint(new Endpoint(
            httpContext => Task.CompletedTask,
            new EndpointMetadataCollection(new EnableRateLimitingAttribute("strict")),
            "rate-limit-enabled"));

        await middleware.InvokeAsync(context, Substitute.For<IScopedLog>());

        limiterCalled.Should().BeTrue();
        nextCalled.Should().BeTrue();
    }

    [Fact]
    public async Task PreAuth_Rejection_Log_Should_Redact_Ip_And_Partition()
    {
        const string rawPartition = "api-key:secret-value";
        const string rawIp = "203.0.113.10";
        var rule = new SensitivePreAuthRule();
        var result = RateLimitRuleResult.DenyRequest(rawPartition);
        var limiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
        {
            httpContext.SetRateLimitRuleMatch(rule, result);
            return result.Partition;
        });
        var middleware = new PreAuthRateLimitingMiddleware(
            _ => throw new InvalidOperationException("Rejected request should not reach next middleware."),
            new DrnPreAuthRateLimiter(limiter),
            CreateTelemetry(),
            new DrnAppFeatures(),
            CreateSecuritySettings());
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(rawIp);
        var scopedLog = Substitute.For<IScopedLog>();

        await middleware.InvokeAsync(context, scopedLog);

        context.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        scopedLog.Received().Add("PreAuthRateLimitRejectedIp", Arg.Is<object>(value => IsRedacted(value, rawIp)));
        scopedLog.Received().Add("PreAuthRateLimitRejectedPartition", Arg.Is<object>(value => IsRedacted(value, rawPartition)));
        scopedLog.Received().Add("PreAuthRateLimitRejectedAction", "deny");
        scopedLog.DidNotReceive().Add("PreAuthRateLimitRejectedIp", rawIp);
        scopedLog.DidNotReceive().Add("PreAuthRateLimitRejectedPartition", rawPartition);
    }

    [Fact]
    public async Task Token_Bucket_Burst_Should_Log_Rejection_Only_After_Capacity_Is_Exhausted()
    {
        var rule = new SensitivePreAuthRule();
        var result = RateLimitRuleResult.TokenBucket("burst", _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = 2,
            TokensPerPeriod = 1,
            ReplenishmentPeriod = TimeSpan.FromSeconds(60),
            AutoReplenishment = false,
            QueueLimit = 0
        });
        using var limiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            context.SetRateLimitRuleMatch(rule, result);
            return result.Partition;
        });
        var accepted = 0;
        var middleware = new PreAuthRateLimitingMiddleware(_ =>
        {
            accepted++;
            return Task.CompletedTask;
        }, new DrnPreAuthRateLimiter(limiter), CreateTelemetry(), new DrnAppFeatures(), CreateSecuritySettings());
        var log = Substitute.For<IScopedLog>();

        for (var request = 0; request < 2; request++)
            await middleware.InvokeAsync(new DefaultHttpContext(), log);

        accepted.Should().Be(2);
        log.DidNotReceive().Add("PreAuthRateLimitRejected", Arg.Any<object>());
        log.DidNotReceive().Add("PreAuthRateLimitRejectedAction", Arg.Any<object>());

        var rejected = new DefaultHttpContext();
        await middleware.InvokeAsync(rejected, log);

        accepted.Should().Be(2);
        rejected.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        log.Received(1).Add("PreAuthRateLimitRejected", true);
        log.Received(1).Add("PreAuthRateLimitRejectedAction", "limit");
    }

    [Fact]
    public void Partition_Log_Format_Should_Allow_Explicit_PlainText_Audit_Mode()
    {
        const string rawPartition = "tenant:known-customer";
        var options = new DrnRateLimitOptions { PartitionLogMode = RateLimitPartitionLogMode.PlainText };

        var formatted = RateLimitPartitionRedactor.Format(rawPartition, options, CreateSecuritySettings());

        formatted.Should().Be(rawPartition);
    }

    [Fact]
    public async Task PreAuth_RuleChain_Should_Not_Evaluate_Scoped_Rules()
    {
        var services = new ServiceCollection();
        services.AddScoped<IScopedRateLimitRule, ThrowingPreAuthScopedRule>();
        services.AddSingleton<RateLimitRuleRegistry>();
        await using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<RateLimitRuleRegistry>();
        var limiter = RateLimitRuleChainFactory.Create(
            registry,
            RateLimitRulePhase.PreAuth,
            static (rule, httpContext) => rule.EvaluatePreAuth(httpContext),
            includeScopedRules: false);
        using var scope = provider.CreateScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };

        using var lease = await limiter.AcquireAsync(context);

        lease.IsAcquired.Should().BeTrue();
    }

    [Fact]
    public async Task PostAuth_Scoped_Rules_Should_Evaluate_All_Matching_Rules()
    {
        var services = new ServiceCollection();
        services.AddScoped<IScopedRateLimitRule, FirstComposedScopedRule>();
        services.AddScoped<IScopedRateLimitRule, SecondComposedScopedRule>();
        services.AddSingleton<RateLimitRuleRegistry>();
        await using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<RateLimitRuleRegistry>();
        var limiter = RateLimitRuleChainFactory.Create(
            registry,
            RateLimitRulePhase.PostAuth,
            static (rule, httpContext) => rule.EvaluatePostAuth(httpContext));
        using var scope = provider.CreateScope();
        var context = CreateScopedRuleContext(scope.ServiceProvider);

        using var lease = await limiter.AcquireAsync(context);

        lease.IsAcquired.Should().BeTrue();
        GetRuleHits(context).Should().Equal("first", "second");
    }

    [Theory]
    [DataInlineUnit(false, false, "short")]
    [DataInlineUnit(true, true, "singleton-short")]
    [DataInlineUnit(true, false, "short")]
    public async Task PostAuth_Same_Order_ShortCircuit_Rule_Should_Run_First_Across_Lifetimes(
        bool normalSingleton, bool shortCircuitSingleton, string expectedHit)
    {
        var services = new ServiceCollection();
        if (normalSingleton)
            services.AddSingleton<ISingletonRateLimitRule, NormalSingletonRule>();
        else
            services.AddScoped<IScopedRateLimitRule, NormalScopedRule>();
        if (shortCircuitSingleton)
            services.AddSingleton<ISingletonRateLimitRule, SameOrderShortCircuitSingletonRule>();
        else
            services.AddScoped<IScopedRateLimitRule, SameOrderShortCircuitScopedRule>();
        services.AddSingleton<RateLimitRuleRegistry>();
        await using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<RateLimitRuleRegistry>();
        var limiter = RateLimitRuleChainFactory.Create(
            registry,
            RateLimitRulePhase.PostAuth,
            static (rule, httpContext) => rule.EvaluatePostAuth(httpContext));
        using var scope = provider.CreateScope();
        var context = CreateScopedRuleContext(scope.ServiceProvider);

        using var lease = await limiter.AcquireAsync(context);

        lease.IsAcquired.Should().BeTrue();
        GetRuleHits(context).Should().Equal(expectedHit);
    }

    [Fact]
    public async Task PostAuth_Scoped_ShortCircuit_Rule_Should_Continue_When_Not_Matched()
    {
        var services = new ServiceCollection();
        services.AddScoped<IScopedRateLimitRule, NoMatchShortCircuitScopedRule>();
        services.AddScoped<IScopedRateLimitRule, NormalScopedRule>();
        services.AddSingleton<RateLimitRuleRegistry>();
        await using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<RateLimitRuleRegistry>();
        var limiter = RateLimitRuleChainFactory.Create(
            registry,
            RateLimitRulePhase.PostAuth,
            static (rule, httpContext) => rule.EvaluatePostAuth(httpContext));
        using var scope = provider.CreateScope();
        var context = CreateScopedRuleContext(scope.ServiceProvider);

        using var lease = await limiter.AcquireAsync(context);

        lease.IsAcquired.Should().BeTrue();
        GetRuleHits(context).Should().Equal("short-null", "normal");
    }

    [Fact]
    public async Task PostAuth_Deny_Rule_Should_Reject_And_Stop_Remaining_Rules()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISingletonRateLimitRule, NormalSingletonRule>();
        services.AddSingleton<ISingletonRateLimitRule, SameOrderDenySingletonRule>();
        services.AddSingleton<RateLimitRuleRegistry>();
        await using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<RateLimitRuleRegistry>();
        var limiter = RateLimitRuleChainFactory.Create(
            registry,
            RateLimitRulePhase.PostAuth,
            static (rule, httpContext) => rule.EvaluatePostAuth(httpContext));
        using var scope = provider.CreateScope();
        var context = CreateScopedRuleContext(scope.ServiceProvider);

        using var lease = await limiter.AcquireAsync(context);

        lease.IsAcquired.Should().BeFalse();
        GetRuleHits(context).Should().Equal("singleton-deny");
        context.GetRateLimitRuleMatch()!.Value.Result.Action.Should().Be(RateLimitRuleAction.Deny);
        context.GetRejectedRateLimitRuleMatch()!.Value.Result.Action.Should().Be(RateLimitRuleAction.Deny);
    }

    [Fact]
    public async Task PostAuth_Policy_Rule_Should_Run_Only_For_Matching_EnableRateLimiting_Metadata()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISingletonRateLimitRule, StrictPolicySingletonRule>();
        services.AddSingleton<RateLimitRuleRegistry>();
        await using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<RateLimitRuleRegistry>();
        var limiter = RateLimitRuleChainFactory.Create(
            registry,
            RateLimitRulePhase.PostAuth,
            static (rule, httpContext) => rule.EvaluatePostAuth(httpContext));
        var globalContext = CreateScopedRuleContext(provider);
        var strictContext = CreateScopedRuleContext(provider);
        SetRateLimitPolicy(strictContext, StrictPolicyName);

        using var globalLease = await limiter.AcquireAsync(globalContext);
        using var strictLease = await limiter.AcquireAsync(strictContext);

        globalLease.IsAcquired.Should().BeTrue();
        strictLease.IsAcquired.Should().BeTrue();
        GetRuleHits(globalContext).Should().BeEmpty();
        GetRuleHits(strictContext).Should().Equal("strict-policy");
    }

    [Fact]
    public void Rule_Registry_Should_Reject_Blank_Policy_Name()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISingletonRateLimitRule, BlankPolicySingletonRule>();
        services.AddSingleton<RateLimitRuleRegistry>();
        using var provider = services.BuildServiceProvider();

        Action act = () => provider.GetRequiredService<RateLimitRuleRegistry>();

        act.Should().Throw<ConfigurationException>()
            .WithMessage("*PolicyName*non-empty*");
    }

    [Fact]
    public async Task PostAuth_Scoped_Rules_Should_Preserve_Global_Order_With_Singleton_Rules()
    {
        var services = new ServiceCollection();
        services.AddScoped<IScopedRateLimitRule, LowOrderNoMatchScopedRule>();
        services.AddSingleton<ISingletonRateLimitRule, MidOrderSingletonRule>();
        services.AddScoped<IScopedRateLimitRule, HighOrderAllowScopedRule>();
        services.AddSingleton<RateLimitRuleRegistry>();
        await using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<RateLimitRuleRegistry>();
        var limiter = RateLimitRuleChainFactory.Create(
            registry,
            RateLimitRulePhase.PostAuth,
            static (rule, httpContext) => rule.EvaluatePostAuth(httpContext));
        using var scope = provider.CreateScope();
        var context = CreateScopedRuleContext(scope.ServiceProvider);

        using var lease = await limiter.AcquireAsync(context);

        lease.IsAcquired.Should().BeTrue();
        GetRuleHits(context).Should().Equal("low-null", "singleton", "high-allow");
    }

    [Fact]
    public async Task PostAuth_Options_Should_Preserve_AddRateLimiter_Customizations()
    {
        using var appSettings = SettingsProvider.Development();
        var services = new ServiceCollection();
        OnRejectedContext? observedContext = null;
        CancellationToken observedToken = default;
        var observedStatus = 0;
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status418ImATeapot;
            options.OnRejected = (context, token) =>
            {
                observedContext = context;
                observedToken = token;
                observedStatus = context.HttpContext.Response.StatusCode;
                return ValueTask.CompletedTask;
            };
            options.AddTokenBucketLimiter("strict", opt =>
            {
                opt.TokenLimit = 10;
                opt.ReplenishmentPeriod = TimeSpan.FromMinutes(1);
                opt.TokensPerPeriod = 10;
                opt.QueueLimit = 0;
            });
        });
        services.AddSingleton<RateLimitRuleRegistry>();
        services.AddSingleton(new DrnAppFeatures { RateLimit = new DrnRateLimitOptions { PartitionLogMode = RateLimitPartitionLogMode.PlainText } });
        services.AddScoped<IScopedLog>(_ => new ScopedLog(appSettings));
        services.AddSingleton<RateLimitTelemetry>();
        services.AddSingleton<IAppSecuritySettings>(CreateSecuritySettings());
        using var provider = services.BuildServiceProvider();

        var options = new RateLimiterOptionsTestProgram().CreatePostAuthOptions(provider);

        GetPolicyMap(options).Contains("strict").Should().BeTrue();
        options.RejectionStatusCode.Should().Be(StatusCodes.Status418ImATeapot);
        options.OnRejected.Should().NotBeNull();
        options.GlobalLimiter.Should().NotBeNull();
        using var globalLimiter = options.GlobalLimiter;
        using var scope = provider.CreateScope();
        using var limiter = new ConcurrencyLimiter(new ConcurrencyLimiterOptions { PermitLimit = 1, QueueLimit = 0 });
        using var heldLease = limiter.AttemptAcquire();
        using var rejectedLease = limiter.AttemptAcquire();
        rejectedLease.IsAcquired.Should().BeFalse();
        using var cancellation = new CancellationTokenSource();
        var rejection = new OnRejectedContext
        {
            HttpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider }, Lease = rejectedLease
        };

        await options.OnRejected!(rejection, cancellation.Token);

        observedContext.Should().BeSameAs(rejection);
        observedToken.Should().Be(cancellation.Token);
        observedStatus.Should().Be(StatusCodes.Status418ImATeapot);
        scope.ServiceProvider.GetRequiredService<IScopedLog>().GetLogs()["PostAuthRateLimitRejectedAction"]
            .Should().Be("unknown");
    }

    [Fact]
    public void Telemetry_Should_Expose_Rule_Action_Tag()
    {
        var context = new DefaultHttpContext();
        var result = RateLimitRuleResult.AllowRequest("health");
        context.SetRateLimitRuleMatch(new TelemetryAllowRule(), result);

        var tags = RateLimitTelemetry.CreateTags(context, RateLimitRulePhase.PostAuth, "acquired", context.GetRateLimitRuleMatch());

        tags.Should().Contain(tag => tag.Key == "drn.rate_limiting.action" && tag.Value != null && tag.Value.ToString() == "allow");
    }

    private sealed class AlternateClientErrorController(IScopedLog log, IDiagnosticSanitizer sanitizer)
        : ClientErrorControllerBase(log, sanitizer);

    private sealed class AccountRateLimitRule(DrnAppFeatures features) : ScopedRateLimitRule
    {
        public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context)
        {
            var partitionKey = Get.RateLimit.AccountPartition;
            if (partitionKey == null)
                return null;

            return RateLimitRuleResult.TokenBucket(partitionKey, _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = features.RateLimit.TokenLimit,
                ReplenishmentPeriod = TimeSpan.FromSeconds(features.RateLimit.ReplenishmentSeconds),
                TokensPerPeriod = features.RateLimit.TokensPerPeriod,
                QueueLimit = 0,
                AutoReplenishment = true
            });
        }
    }

    private const string StrictPolicyName = "strict";
    private const string AccountIdClaimType = "AccountId";
    private const string TenantIdClaimType = "TenantId";
    private const string RuleHitsKey = "__rate_limit_rule_hits";

    private static RateLimitTelemetry CreateTelemetry()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        return new RateLimitTelemetry(provider);
    }

    private static AppSecuritySettings CreateSecuritySettings() => new(new DrnAppFeatures());

    private static DefaultHttpContext CreateScopedRuleContext(IServiceProvider serviceProvider)
    {
        var context = new DefaultHttpContext { RequestServices = serviceProvider };
        context.Items[RuleHitsKey] = new List<string>();

        return context;
    }

    private static void SetRateLimitPolicy(HttpContext context, string policyName) =>
        context.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new EnableRateLimitingAttribute(policyName)),
            $"rate-limit-{policyName}"));

    private static List<string> GetRuleHits(HttpContext context) => (List<string>)context.Items[RuleHitsKey]!;

    private static void AddRuleHit(HttpContext context, string hit) => GetRuleHits(context).Add(hit);

    private static bool IsRedacted(object? value, string rawValue) =>
        value is string text
        && text.StartsWith("blake3-keyed:", StringComparison.Ordinal)
        && !text.Contains(rawValue, StringComparison.Ordinal);

    private static IDictionary GetPolicyMap(RateLimiterOptions options)
    {
        var property = typeof(RateLimiterOptions).GetProperty("PolicyMap", BindingFlag.Instance);
        property.Should().NotBeNull("ASP.NET Core RateLimiterOptions should retain configured policy registrations");

        return (IDictionary)property!.GetValue(options)!;
    }

    private static RateLimitRuleResult TestTokenBucket(string partitionKey) =>
        RateLimitRuleResult.TokenBucket(partitionKey, _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = 10,
            ReplenishmentPeriod = TimeSpan.FromMinutes(1),
            TokensPerPeriod = 10,
            QueueLimit = 0,
            AutoReplenishment = true
        });

    private sealed class ThrowingPreAuthScopedRule : ScopedRateLimitRule
    {
        public override RateLimitRuleResult? EvaluatePreAuth(HttpContext context) =>
            throw new InvalidOperationException("Pre-auth limiter must not evaluate scoped rules.");
    }

    private sealed class SensitivePreAuthRule : SingletonRateLimitRule
    {
    }

    private sealed class TelemetryAllowRule : SingletonRateLimitRule
    {
    }

    private sealed class FirstComposedScopedRule : ScopedRateLimitRule
    {
        public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context)
        {
            AddRuleHit(context, "first");
            return TestTokenBucket("first");
        }
    }

    private sealed class SecondComposedScopedRule : ScopedRateLimitRule
    {
        public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context)
        {
            AddRuleHit(context, "second");
            return TestTokenBucket("second");
        }
    }

    private sealed class NormalScopedRule : ScopedRateLimitRule
    {
        public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context)
        {
            AddRuleHit(context, "normal");
            return TestTokenBucket("normal");
        }
    }

    private sealed class SameOrderShortCircuitScopedRule : ScopedRateLimitRule
    {
        public override bool ShortCircuitOnMatch => true;

        public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context)
        {
            AddRuleHit(context, "short");
            return RateLimitRuleResult.AllowRequest("short");
        }
    }

    private sealed class NoMatchShortCircuitScopedRule : ScopedRateLimitRule
    {
        public override bool ShortCircuitOnMatch => true;

        public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context)
        {
            AddRuleHit(context, "short-null");
            return null;
        }
    }

    private sealed class LowOrderNoMatchScopedRule : ScopedRateLimitRule
    {
        public override int Order => -100;

        public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context)
        {
            AddRuleHit(context, "low-null");
            return null;
        }
    }

    private sealed class MidOrderSingletonRule : SingletonRateLimitRule
    {
        public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context)
        {
            AddRuleHit(context, "singleton");
            return TestTokenBucket("singleton");
        }
    }

    private sealed class StrictPolicySingletonRule : SingletonRateLimitRule
    {
        public override string? PolicyName => StrictPolicyName;

        public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context)
        {
            AddRuleHit(context, "strict-policy");
            return TestTokenBucket("strict-policy");
        }
    }

    private sealed class BlankPolicySingletonRule : SingletonRateLimitRule
    {
        public override string? PolicyName => " ";
    }

    private sealed class NormalSingletonRule : SingletonRateLimitRule
    {
        public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context)
        {
            AddRuleHit(context, "singleton-normal");
            return TestTokenBucket("singleton-normal");
        }
    }

    private sealed class SameOrderShortCircuitSingletonRule : SingletonRateLimitRule
    {
        public override bool ShortCircuitOnMatch => true;

        public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context)
        {
            AddRuleHit(context, "singleton-short");
            return RateLimitRuleResult.AllowRequest("singleton-short");
        }
    }

    private sealed class SameOrderDenySingletonRule : SingletonRateLimitRule
    {
        public override bool ShortCircuitOnMatch => true;

        public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context)
        {
            AddRuleHit(context, "singleton-deny");
            return RateLimitRuleResult.DenyRequest("singleton-deny");
        }
    }

    private sealed class HighOrderAllowScopedRule : ScopedRateLimitRule
    {
        public override int Order => 100;
        public override bool ShortCircuitOnMatch => true;

        public override RateLimitRuleResult? EvaluatePostAuth(HttpContext context)
        {
            AddRuleHit(context, "high-allow");
            return RateLimitRuleResult.AllowRequest("high-allow");
        }
    }

    private sealed class RateLimiterOptionsTestProgram : DrnProgramBase<RateLimiterOptionsTestProgram>, IDrnProgram
    {
        static Task IDrnProgram.Main(string[] args) => Task.CompletedTask;

        public RateLimiterOptions CreatePostAuthOptions(IServiceProvider serviceProvider) =>
            CreatePostAuthRateLimiterOptions(serviceProvider, Substitute.For<IAppSettings>());

        protected override Task AddServicesAsync(WebApplicationBuilder builder, IAppSettings appSettings, IScopedLog scopedLog) =>
            Task.CompletedTask;
    }
}
