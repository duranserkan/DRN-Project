using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Auth;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Middlewares;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Auth;

public class MfaMiddlewareTests
{
    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Policy_Resolution_Should_Respect_Provider_Caching_And_Request_Boundaries(
        DrnTestContextUnit context, bool cacheable)
    {
        var provider = Substitute.For<IAuthorizationPolicyProvider>();
        provider.AllowsCachingPolicies.Returns(cacheable);
        var initial = new AuthorizationPolicyBuilder("First").RequireAuthenticatedUser().Build();
        var updated = new AuthorizationPolicyBuilder("Second").RequireAuthenticatedUser().Build();
        provider.GetPolicyAsync("selected").Returns(initial);
        context.ServiceCollection.AddSingleton(provider);
        var endpoint = new Endpoint(_ => Task.CompletedTask,
            new EndpointMetadataCollection(new AuthorizeAttribute("selected")), "selected");
        var http = new DefaultHttpContext { RequestServices = context };
        http.SetEndpoint(endpoint);

        var first = await MfaPolicyProof.ResolvePolicyAsync(http);
        provider.GetPolicyAsync("selected").Returns(updated);
        var second = await MfaPolicyProof.ResolvePolicyAsync(http);
        second!.AuthenticationSchemes.Should().Equal(cacheable ? "First" : "Second");
        if (cacheable)
            second.Should().BeSameAs(first);

        http.SetEndpoint(new Endpoint(_ => Task.CompletedTask, endpoint.Metadata, "replacement"));
        (await MfaPolicyProof.ResolvePolicyAsync(http))!.AuthenticationSchemes.Should().Equal("Second");

        var otherRequest = new DefaultHttpContext { RequestServices = context };
        otherRequest.SetEndpoint(endpoint);
        (await MfaPolicyProof.ResolvePolicyAsync(otherRequest))!.AuthenticationSchemes.Should().Equal("Second");
    }

    [Theory]
    [DataInlineUnit]
    public async Task Policy_Resolution_Should_Cache_Null_And_Respect_Provider_Replacement(DrnTestContextUnit context)
    {
        var provider = Substitute.For<IAuthorizationPolicyProvider>();
        provider.AllowsCachingPolicies.Returns(true);
        provider.GetFallbackPolicyAsync().Returns(Task.FromResult<AuthorizationPolicy?>(null));
        context.ServiceCollection.AddSingleton(provider);
        var http = new DefaultHttpContext { RequestServices = context };

        (await MfaPolicyProof.ResolvePolicyAsync(http)).Should().BeNull();
        (await MfaPolicyProof.ResolvePolicyAsync(http)).Should().BeNull();
        await provider.Received(1).GetFallbackPolicyAsync();

        var replacement = Substitute.For<IAuthorizationPolicyProvider>();
        replacement.AllowsCachingPolicies.Returns(true);
        replacement.GetFallbackPolicyAsync().Returns(new AuthorizationPolicyBuilder("Replacement").RequireAuthenticatedUser().Build());
        using var services = new ServiceCollection().AddSingleton(replacement).BuildServiceProvider();
        http.RequestServices = services;
        (await MfaPolicyProof.ResolvePolicyAsync(http))!.AuthenticationSchemes.Should().Equal("Replacement");
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Exemption_Discovery_Should_Preserve_Request_Principal_Regardless_Of_Ambient_Mfa(
        DrnTestContextUnit context, bool ambientMfaCompleted)
    {
        const string scheme = "CustomApiKey";
        var options = new MfaExemptionOptions();
        options.MapFromConfig(new MfaExemptionConfig { ExemptAuthSchemes = [scheme] });
        var initialIdentity = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "user-1"), new Claim(ClaimTypes.Role, "BaseRole")
        ], "DefaultCookie");
        if (ambientMfaCompleted)
            initialIdentity.AddClaim(new Claim(ClaimConventions.AuthenticationMethodReference, MfaClaimValues.Amr));
        var initial = new ClaimsPrincipal(initialIdentity);
        var exemptIdentity = new ClaimsIdentity([
            new Claim(ClaimTypes.Role, "ApiRole"), new Claim("scope", "admin")
        ], scheme);
        var exempt = new ClaimsPrincipal(exemptIdentity);
        var auth = Substitute.For<IAuthenticationService>();
        auth.AuthenticateAsync(Arg.Any<HttpContext>(), scheme)
            .Returns(AuthenticateResult.Success(new AuthenticationTicket(exempt, scheme)));
        context.ServiceCollection.AddSingleton(auth).AddAuthorization();
        var scopedUser = ScopedUser.FromClaimsPrincipal(initial);
        ScopeContext.InitializeForTest(context, scopedUser: scopedUser);
        MfaFor.MfaCompleted.Should().Be(ambientMfaCompleted);
        var http = new DefaultHttpContext { RequestServices = ScopeContext.Services, User = initial };
        SelectPolicy(http, scheme);

        await new MfaExemptionMiddleware(_ => Task.CompletedTask).InvokeAsync(http, scopedUser, options);

        scopedUser.ExemptionScheme.Should().Be(scheme);
        scopedUser.ExemptionPrincipal.Should().BeSameAs(exempt);
        scopedUser.HasExemptionScheme.Should().BeTrue();
        scopedUser.IsInRole("BaseRole").Should().BeTrue();
        scopedUser.IsInRole("ApiRole").Should().BeFalse();
        http.User.Should().BeSameAs(initial);
        http.User.Identities.Should().NotContain(exemptIdentity);
    }

    [Theory]
    [DataInlineUnit]
    public async Task Exemption_Discovery_Should_Authenticate_Only_The_Selected_Scheme(DrnTestContextUnit context)
    {
        const string certScheme = "ClientCert";
        const string apiKeyScheme = "CustomApiKey";
        var options = new MfaExemptionOptions();
        options.MapFromConfig(new MfaExemptionConfig { ExemptAuthSchemes = [certScheme, apiKeyScheme] });
        var initial = new ClaimsPrincipal(new ClaimsIdentity());
        var cert = new ClaimsPrincipal(new ClaimsIdentity([new Claim("thumbprint", "abc")], certScheme));
        var key = new ClaimsPrincipal(new ClaimsIdentity([new Claim("key", "xyz")], apiKeyScheme));
        var auth = Substitute.For<IAuthenticationService>();
        auth.AuthenticateAsync(Arg.Any<HttpContext>(), certScheme)
            .Returns(AuthenticateResult.Success(new AuthenticationTicket(cert, certScheme)));
        auth.AuthenticateAsync(Arg.Any<HttpContext>(), apiKeyScheme)
            .Returns(AuthenticateResult.Success(new AuthenticationTicket(key, apiKeyScheme)));
        context.ServiceCollection.AddSingleton(auth).AddAuthorization();
        var scopedUser = ScopedUser.FromClaimsPrincipal(initial);
        ScopeContext.InitializeForTest(context, scopedUser: scopedUser);
        var http = new DefaultHttpContext { RequestServices = ScopeContext.Services, User = initial };
        SelectPolicy(http, certScheme);

        await new MfaExemptionMiddleware(_ => Task.CompletedTask).InvokeAsync(http, scopedUser, options);

        scopedUser.ExemptionScheme.Should().Be(certScheme);
        scopedUser.ExemptionPrincipal.Should().BeSameAs(cert);
        scopedUser.HasExemptionScheme.Should().BeTrue();
        await auth.DidNotReceive().AuthenticateAsync(Arg.Any<HttpContext>(), apiKeyScheme);
    }

    [Theory]
    [DataInlineUnit("/LOGIN", "/login", "/logout", StatusCodes.Status401Unauthorized)]
    [DataInlineUnit("/LOGOUT", "/login", "/logout", StatusCodes.Status401Unauthorized)]
    [DataInlineUnit("/LOGIN", "~/login?source=app", "/logout", StatusCodes.Status401Unauthorized)]
    [DataInlineUnit("/LOGOUT", "/login", "/logout#done", StatusCodes.Status401Unauthorized)]
    [DataInlineUnit("/dashboard", "/login", "/logout", StatusCodes.Status302Found)]
    public async Task Redirection_Should_Snapshot_Pages_And_Exclude_Login_And_Logout_Ignoring_Case(
        DrnTestContextUnit context, string path, string login, string logout, int expectedStatus)
    {
        context.ServiceCollection.AddAuthorization();
        var evaluator = Substitute.For<IPolicyEvaluator>();
        evaluator.AuthenticateAsync(Arg.Any<AuthorizationPolicy>(), Arg.Any<HttpContext>())
            .Returns(AuthenticateResult.NoResult());
        context.ServiceCollection.AddSingleton(evaluator);
        var http = new DefaultHttpContext { RequestServices = context, Request = { Path = path } };
        SelectPolicy(http, "Cookies");
        HashSet<string> pages = ["/Login", "/Logout", "/Dashboard"];
        var options = PageOptions(pages, login);
        options.Value.MfaRedirection.LogoutUrl = logout;
        var middleware = new MfaRedirectionMiddleware(Unauthorized, options);

        pages.Should().HaveCount(3);
        pages.Clear();
        options.Value.MfaRedirection.LoginUrl = "/changed";
        await middleware.InvokeAsync(http);

        http.Response.StatusCode.Should().Be(expectedStatus);
        if (expectedStatus == StatusCodes.Status302Found)
            http.Response.Headers.Location.ToString().Should().StartWith("/login?");
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Redirection_Should_Use_Policy_Selected_Principal_Instead_Of_Cookie_Exemption(
        DrnTestContextUnit context, bool selectedPrincipalIsExempt)
    {
        var exemptions = new MfaExemptionOptions();
        exemptions.MapFromConfig(new MfaExemptionConfig { ExemptAuthSchemes = ["Cookies", "CustomApiKey"] });
        context.ServiceCollection.AddSingleton(exemptions).AddAuthorization();
        var cookiePrincipal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user-1")], "Cookies"));
        var selectedPrincipal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user-2")], "CustomApiKey"));
        var evaluator = Substitute.For<IPolicyEvaluator>();
        evaluator.AuthenticateAsync(Arg.Any<AuthorizationPolicy>(), Arg.Any<HttpContext>())
            .Returns(call =>
            {
                call.Arg<HttpContext>().User = selectedPrincipal;
                return AuthenticateResult.Success(new AuthenticationTicket(selectedPrincipal, "CustomApiKey"));
            });
        context.ServiceCollection.AddSingleton(evaluator);
        var scopedUser = ScopedUser.FromClaimsPrincipal(cookiePrincipal);
        scopedUser.SetExemption("Cookies", cookiePrincipal);
        ScopeContext.InitializeForTest(context, scopedUser: scopedUser);
        var http = new DefaultHttpContext
        {
            RequestServices = ScopeContext.Services, User = cookiePrincipal, Request = { Path = "/app/dashboard" }
        };
        SelectPolicy(http, "CustomApiKey");
        var proof = selectedPrincipalIsExempt
            ? new ExemptionProof("CustomApiKey", selectedPrincipal)
            : new ExemptionProof("Cookies", cookiePrincipal);
        MfaPolicyProof.SetSelected(http, [new(proof.Scheme, proof.Scheme, proof.Principal)]);
        var nextCalled = false;
        var middleware = new MfaRedirectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, PageOptions(["/app/dashboard"]));

        await middleware.InvokeAsync(http);

        await evaluator.Received(1).AuthenticateAsync(
            Arg.Is<AuthorizationPolicy>(policy => policy.AuthenticationSchemes.Contains("CustomApiKey")), http);
        http.User.Should().BeSameAs(selectedPrincipal);
        scopedUser.ExemptionPrincipal.Should().BeSameAs(cookiePrincipal);
        nextCalled.Should().Be(selectedPrincipalIsExempt);
        http.Response.StatusCode.Should().Be(selectedPrincipalIsExempt ? 200 : 302);
        http.Response.Headers.Location.ToString().Should().Be(selectedPrincipalIsExempt ? string.Empty : "/login");
    }

    [Theory]
    [DataInlineUnit("", "", "/login")]
    [DataInlineUnit("/api", "", "/api/login")]
    [DataInlineUnit("", MfaClaimValues.MfaInProgress, "/mfa-login")]
    [DataInlineUnit("/api", MfaClaimValues.MfaInProgress, "/api/mfa-login")]
    [DataInlineUnit("", MfaClaimValues.MfaSetupRequired, "/mfa-setup")]
    [DataInlineUnit("/api", MfaClaimValues.MfaSetupRequired, "/api/mfa-setup")]
    public async Task Mfa_Destinations_Should_Preserve_PathBase(
        DrnTestContextUnit context, string pathBase, string state, string expectedLocation)
    {
        context.ServiceCollection.AddAuthorization();
        var user = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimConventions.AuthenticationMethod, state)], "Cookies"));
        var evaluator = Substitute.For<IPolicyEvaluator>();
        evaluator.AuthenticateAsync(Arg.Any<AuthorizationPolicy>(), Arg.Any<HttpContext>())
            .Returns(AuthenticateResult.Success(new AuthenticationTicket(user, "Cookies")));
        context.ServiceCollection.AddSingleton(evaluator);
        var http = new DefaultHttpContext { RequestServices = context, User = user };
        http.Request.PathBase = pathBase;
        http.Request.Path = "/swagger";
        SelectPolicy(http, "Cookies");
        var nextCalled = false;
        var middleware = new MfaRedirectionMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        }, PageOptions(["/swagger"]));

        await middleware.InvokeAsync(http);

        nextCalled.Should().BeFalse();
        http.Response.StatusCode.Should().Be(StatusCodes.Status302Found);
        http.Response.Headers.Location.ToString().Should().Be(expectedLocation);
    }

    [Theory]
    [DataInlineUnit(MfaClaimValues.MfaInProgress, "~/verify", "/verify", "/app/verify")]
    [DataInlineUnit(MfaClaimValues.MfaInProgress, "/verify?step=2", "/verify", "/app/verify?step=2")]
    [DataInlineUnit(MfaClaimValues.MfaInProgress, "~/verify%20code", "/verify%20code", "/app/verify%20code")]
    [DataInlineUnit(MfaClaimValues.MfaSetupRequired, "~/set%20up?step=1#code", "/set up", "/app/set%20up?step=1#code")]
    [DataInlineUnit(MfaClaimValues.MfaSetupRequired, "~", "/", "/app/")]
    public async Task Pending_Mfa_Should_Redirect_Once_And_Allow_The_Destination(
        DrnTestContextUnit context, string state, string destination, string path, string expectedLocation)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimConventions.AuthenticationMethod, state)], "Cookies"));
        var evaluator = Substitute.For<IPolicyEvaluator>();
        evaluator.AuthenticateAsync(Arg.Any<AuthorizationPolicy>(), Arg.Any<HttpContext>())
            .Returns(AuthenticateResult.Success(new AuthenticationTicket(user, "Cookies")));
        context.ServiceCollection.AddSingleton(evaluator).AddAuthorization();
        var options = PageOptions(["/dashboard", path]);
        if (state == MfaClaimValues.MfaInProgress)
            options.Value.MfaRedirection.MfaLoginUrl = destination;
        else
            options.Value.MfaRedirection.MfaSetupUrl = destination;

        var middleware = new MfaRedirectionMiddleware(http =>
        {
            http.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        }, options);
        var initial = new DefaultHttpContext
        {
            RequestServices = context, User = user, Request = { PathBase = "/app", Path = "/dashboard" }
        };
        SelectPolicy(initial, "Cookies");
        await middleware.InvokeAsync(initial);
        initial.Response.StatusCode.Should().Be(StatusCodes.Status302Found);
        initial.Response.Headers.Location.ToString().Should().Be(expectedLocation);

        var target = new DefaultHttpContext
        {
            RequestServices = context, User = user, Request = { PathBase = "/app", Path = PathString.FromUriComponent(path) }
        };
        SelectPolicy(target, "Cookies");
        await middleware.InvokeAsync(target);
        await evaluator.Received(1).AuthenticateAsync(Arg.Any<AuthorizationPolicy>(), target);
        target.Response.StatusCode.Should().Be(StatusCodes.Status204NoContent);
        target.Response.Headers.Location.ToString().Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("", "/login", "/login", "")]
    [DataInlineUnit("/api", "/login", "/api/login", "")]
    [DataInlineUnit("/gateway/api", "/login", "/gateway/api/login", "?tag=one&tag=two&next=%2Fitems%3Fx%3D1&empty=&flag")]
    [DataInlineUnit("/api", "https://identity.example/login", "https://identity.example/login", "?q=a%20b")]
    [DataInlineUnit("/api", "//identity.example/login", "//identity.example/login", "")]
    public async Task Unauthorized_Redirection_Should_Preserve_Public_ReturnUrl(
        DrnTestContextUnit context, string pathBase, string loginUrl, string expectedLoginUrl, string query)
    {
        context.ServiceCollection.AddAuthorization();
        var evaluator = Substitute.For<IPolicyEvaluator>();
        evaluator.AuthenticateAsync(Arg.Any<AuthorizationPolicy>(), Arg.Any<HttpContext>())
            .Returns(AuthenticateResult.NoResult());
        context.ServiceCollection.AddSingleton(evaluator);
        var http = new DefaultHttpContext { RequestServices = context };
        http.Request.PathBase = pathBase;
        http.Request.Path = "/swagger";
        http.Request.QueryString = new QueryString(query);
        SelectPolicy(http, "Cookies");
        var middleware = new MfaRedirectionMiddleware(Unauthorized, PageOptions(["/swagger"], loginUrl));

        await middleware.InvokeAsync(http);

        http.Response.StatusCode.Should().Be(StatusCodes.Status302Found);
        var location = http.Response.Headers.Location.ToString();
        var separator = location.IndexOf('?');
        separator.Should().BeGreaterThan(0);
        location[..separator].Should().Be(expectedLoginUrl);
        QueryHelpers.ParseQuery(location[separator..])[DrnRedirection.ReturnUrl].ToString()
            .Should().Be(pathBase + "/swagger" + query);
    }

    [Fact]
    public async Task Disabled_Navigation_Should_Preserve_The_Challenge_Even_With_All_Destinations()
    {
        var options = PageOptions(["/dashboard"]);
        options.Value.MfaRedirection.Enabled = false;
        var middleware = new MfaRedirectionMiddleware(Unauthorized, options);
        var http = new DefaultHttpContext { Request = { Path = "/dashboard" } };

        await middleware.InvokeAsync(http);

        http.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        http.Response.Headers.Location.ToString().Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Navigation_Should_Skip_Known_Apis_And_Unmatched_Requests(bool api)
    {
        var http = new DefaultHttpContext { Request = { Path = "/dashboard" } };
        if (api)
            http.SetEndpoint(new Endpoint(Unauthorized, new EndpointMetadataCollection(new ApiControllerAttribute()), "api"));
        var middleware = new MfaRedirectionMiddleware(Unauthorized, PageOptions(["/dashboard"]));

        await middleware.InvokeAsync(http);

        http.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        http.Response.Headers.Location.ToString().Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit]
    public async Task Navigation_Should_Leave_A_Started_Challenge_Intact(DrnTestContextUnit context)
    {
        context.ServiceCollection.AddAuthorization();
        var evaluator = Substitute.For<IPolicyEvaluator>();
        evaluator.AuthenticateAsync(Arg.Any<AuthorizationPolicy>(), Arg.Any<HttpContext>()).Returns(AuthenticateResult.NoResult());
        context.ServiceCollection.AddSingleton(evaluator);
        var http = new DefaultHttpContext { RequestServices = context, Request = { Path = "/dashboard" } };
        SelectPolicy(http, "Cookies");
        var response = Substitute.For<IHttpResponseFeature>();
        response.Headers.Returns(new HeaderDictionary());
        http.Features.Set(response);
        var middleware = new MfaRedirectionMiddleware(request =>
        {
            response.HasStarted.Returns(true);
            return Unauthorized(request);
        }, PageOptions(["/dashboard"]));

        await middleware.InvokeAsync(http);

        http.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        http.Response.Headers.Location.ToString().Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("", null)]
    [DataInlineUnit(MfaClaimValues.MfaInProgress, "/mfa-login")]
    [DataInlineUnit(MfaClaimValues.MfaSetupRequired, "/mfa-setup")]
    public async Task Policy_Exemption_Should_Leave_Other_Requirements_To_Authorization_And_Keep_Pending_Restrictions(
        DrnTestContextUnit context, string state, string? redirect)
    {
        context.ServiceCollection.AddAuthorization();
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimConventions.AuthenticationMethod, state)], "Cookies"));
        var evaluator = Substitute.For<IPolicyEvaluator>();
        evaluator.AuthenticateAsync(Arg.Any<AuthorizationPolicy>(), Arg.Any<HttpContext>())
            .Returns(AuthenticateResult.Success(new AuthenticationTicket(user, "Cookies")));
        context.ServiceCollection.AddSingleton(evaluator);
        var http = new DefaultHttpContext { RequestServices = context, User = user, Request = { Path = "/dashboard" } };
        var policy = new AuthorizationPolicyBuilder("Cookies").RequireRole("Admin").AddRequirements(new MfaExemptRequirement()).Build();
        http.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(policy), "exempt"));
        var middleware = new MfaRedirectionMiddleware(request =>
        {
            request.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }, PageOptions(["/dashboard"]));

        await middleware.InvokeAsync(http);

        http.Response.StatusCode.Should().Be(redirect == null ? StatusCodes.Status403Forbidden : StatusCodes.Status302Found);
        http.Response.Headers.Location.ToString().Should().Be(redirect ?? string.Empty);
    }

    private static IOptions<DrnPageOptions> PageOptions(IReadOnlyCollection<string> pages, string loginUrl = "/login") =>
        Options.Create(new DrnPageOptions
        {
            AppPages = pages,
            MfaRedirection = { Enabled = true, MfaSetupUrl = "/mfa-setup", MfaLoginUrl = "/mfa-login", LoginUrl = loginUrl, LogoutUrl = "/logout" }
        });

    private static Task Unauthorized(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    }

    private static void SelectPolicy(HttpContext context, string scheme)
    {
        var policy = new AuthorizationPolicyBuilder(scheme).RequireAuthenticatedUser().Build();
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(policy), "selected-test-policy"));
    }
}
