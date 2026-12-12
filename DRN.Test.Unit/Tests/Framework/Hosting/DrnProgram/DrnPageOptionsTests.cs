using DRN.Framework.Hosting;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.DrnProgram.Configurators;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Options;
using Sample.Hosted.Pages.User;
using Sample.Hosted.Pages.User.Management;

namespace DRN.Test.Unit.Tests.Framework.Hosting.DrnProgram;

public class DrnPageOptionsTests
{
    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public void ConfigurePages_Should_See_Unique_Razor_Names_And_Respect_Confirmation_Registration(bool confirmation)
    {
        var services = new ServiceCollection();
        RouteEndpoint[] endpoints =
        [
            Page<BadRequestPageModel>("/Errors/Invalid"),
            Page<CustomNotFoundModel>("/Errors/Missing"),
            Page<ServerErrorPageModel>("/SomethingWentWrong"),
            Page<ConfirmationResultModel>("/User/ConfirmationResult")
        ];
        var calls = 0;
        DrnPageConfigurator.Register<DrnPageOptionsTests>(services, options =>
        {
            calls++;
            options.BadRequestPage.Should().Be("/Errors/Invalid");
            options.NotFoundPage.Should().Be("/Errors/Missing");
            options.ServerErrorPage.Should().Be("/SomethingWentWrong");
            options.Confirmation.ResultPage.Should().Be(confirmation ? "/User/ConfirmationResult" : null);
            options.ServerErrorPage = null;
        });
        AddMvcPages(services, [.. endpoints, endpoints[0]]);
        if (confirmation)
            IdentityEmailDelivery.RegisterResendQueue(services);
        using var provider = services.BuildServiceProvider();
        var early = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value;
        calls.Should().Be(1);

        DrnPageConfigurator.ResolvePages(provider, endpoints);

        calls.Should().Be(1);
        early.BadRequestPage.Should().Be("/Errors/Invalid");
        early.NotFoundPage.Should().Be("/Errors/Missing");
        early.ServerErrorPage.Should().BeNull();
        early.Confirmation.ResultPage.Should().Be(confirmation ? "/User/ConfirmationResult" : null);
        using var scope = provider.CreateScope();
        var later = scope.ServiceProvider.GetRequiredService<IOptionsSnapshot<DrnPageOptions>>().Value;
        later.NotFoundPage.Should().Be(early.NotFoundPage);
        later.Confirmation.ResultPage.Should().Be(early.Confirmation.ResultPage);
        later.NotFoundPage = null;
        early.NotFoundPage.Should().Be("/Errors/Missing");
    }

    [Fact]
    public void Mapped_Pages_Should_Replace_Only_Inferred_Defaults()
    {
        var services = new ServiceCollection();
        DrnPageConfigurator.Register<DrnPageOptionsTests>(services, options =>
        {
            options.BadRequestPage.Should().Be("/Unmapped");
            options.NotFoundPage.Should().BeNull();
            options.ServerErrorPage = "/Chosen";
        });
        AddMvcPages(services, [Page<BadRequestPageModel>("/Unmapped"), Page<NotFoundPageModel>("/A"), Page<NotFoundPageModel>("/B")]);
        using var provider = services.BuildServiceProvider();
        var pages = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value;
        DrnPageConfigurator.ResolvePages(provider,
            [Page<NotFoundPageModel>("/B"), Page<ServerErrorPageModel>("/Other"), Page<ServerErrorPageModel>("/Chosen")]);

        pages.BadRequestPage.Should().BeNull();
        pages.NotFoundPage.Should().Be("/B");
        pages.ServerErrorPage.Should().Be("/Chosen");
    }

    [Fact]
    public void Discovery_Should_Reject_Ambiguous_Models_Unless_The_Host_Selects_Or_Disables_The_Page()
    {
        RouteEndpoint[] endpoints = [Page<NotFoundPageModel>("/First"), Page<CustomNotFoundModel>("/Second")];
        var services = new ServiceCollection();
        AddMvcPages(services, endpoints);
        DrnPageConfigurator.Register<DrnPageOptionsTests>(services, options => options.NotFoundPage.Should().BeNull());
        using var provider = services.BuildServiceProvider();
        Action resolve = () => DrnPageConfigurator.ResolvePages(provider, endpoints);
        resolve.Should().Throw<ConfigurationException>().WithMessage("*/First*/Second*NotFoundPage*");

        var pages = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value;
        pages.NotFoundPage = "/Second";
        resolve.Should().NotThrow();
        pages.NotFoundPage.Should().Be("/Second");

        pages.NotFoundPage = null;
        resolve.Should().NotThrow();
        pages.NotFoundPage.Should().BeNull();
    }

    [Theory]
    [DataInlineUnit("enroll", "/enroll")]
    [DataInlineUnit("/enroll team", "/enroll%20team")]
    [DataInlineUnit("/enroll%20team", "/enroll%2520team")]
    public void Mfa_Should_Discover_Browser_Routes_Without_Enabling_Navigation(string template, string expectedUrl)
    {
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection();
        services.AddDrnHosting(new DrnProgramSwaggerOptions(), settings.Configuration);
        RouteEndpoint[] endpoints =
        [
            Page<EnableAuthenticator>("/Security/Setup", template),
            Page<IdentityChallenge>("/Security/Verify", "/doğrulama")
        ];
        AddMvcPages(services, endpoints);
        DrnPageConfigurator.Register<DrnPageOptionsTests>(services, pages =>
        {
            pages.MfaRedirection.MfaSetupUrl.Should().Be(expectedUrl);
            pages.MfaRedirection.MfaLoginUrl.Should().Be("/do%C4%9Frulama");
            pages.MfaRedirection.Enabled.Should().BeFalse();
        });
        using var provider = services.BuildServiceProvider();
        var mfa = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value.MfaRedirection;

        DrnPageConfigurator.ResolvePages(provider, endpoints);

        mfa.MfaSetupUrl.Should().Be(expectedUrl);
        mfa.MfaLoginUrl.Should().Be("/do%C4%9Frulama");
        mfa.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Mfa_Should_Update_Inferred_Routes_After_Mapping_And_Keep_Individual_Overrides()
    {
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection();
        services.AddDrnHosting(new DrnProgramSwaggerOptions(), settings.Configuration);
        AddMvcPages(services,
        [
            Page<EnableAuthenticator>("/Setup", "/initial"),
            Page<LoginWith2Fa>("/Verify", "/challenge"),
            Page<LoginWith2Fa>("/Other", "/other")
        ]);
        DrnPageConfigurator.Register<DrnPageOptionsTests>(services, pages =>
        {
            pages.AppPages = ["/account"];
            pages.MfaRedirection.Enabled = true;
            pages.MfaRedirection.LoginUrl = "/login";
            pages.MfaRedirection.LogoutUrl = "/logout";
            pages.MfaRedirection.MfaSetupUrl = "/chosen";
        });
        using var provider = services.BuildServiceProvider();
        var mfa = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value.MfaRedirection;
        mfa.MfaLoginUrl.Should().BeNull();

        DrnPageConfigurator.ResolvePages(provider,
            [Page<EnableAuthenticator>("/Setup", "/mapped"), Page<LoginWith2Fa>("/Verify", "/mapped-verify")]);

        mfa.MfaSetupUrl.Should().Be("/chosen");
        mfa.MfaLoginUrl.Should().Be("/mapped-verify");
        using var scope = provider.CreateScope();
        var later = scope.ServiceProvider.GetRequiredService<IOptionsSnapshot<DrnPageOptions>>().Value.MfaRedirection;
        later.MfaLoginUrl.Should().Be("/mapped-verify");
        later.MfaLoginUrl = "/custom";
        mfa.MfaLoginUrl.Should().Be("/mapped-verify");
    }

    [Theory]
    [DataInlineUnit("missing")]
    [DataInlineUnit("parameter")]
    [DataInlineUnit("optional")]
    [DataInlineUnit("aliases")]
    [DataInlineUnit("multiple")]
    [DataInlineUnit("shared")]
    public void Mfa_Should_Require_An_Override_For_Unresolved_Routes_Only_When_Enabled(string scenario)
    {
        var services = new ServiceCollection();
        var setup = Page<EnableAuthenticator>("/Setup", "/enroll");
        var challenge = Page<LoginWith2Fa>("/Challenge", "/verify");
        RouteEndpoint[] endpoints = scenario switch
        {
            "missing" => [challenge],
            "parameter" => [challenge, Page<EnableAuthenticator>("/Setup", "/enroll/{tenant}")],
            "optional" => [challenge, Page<EnableAuthenticator>("/Setup", "/enroll/{tenant?}")],
            "aliases" => [challenge, setup, Page<EnableAuthenticator>("/Setup", "/other")],
            "multiple" => [challenge, setup, Page<EnableAuthenticator>("/Other", "/other")],
            "shared" => [challenge, setup, Page<CustomNotFoundModel>("/Other", "/ENROLL")],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        AddMvcPages(services, [setup, challenge]);
        DrnPageConfigurator.Register<DrnPageOptionsTests>(services, _ => { });
        using var provider = services.BuildServiceProvider();
        var mfa = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value.MfaRedirection;
        mfa.MfaSetupUrl.Should().Be("/enroll");
        Action resolve = () => DrnPageConfigurator.ResolvePages(provider, endpoints);

        resolve.Should().NotThrow();
        mfa.MfaSetupUrl.Should().BeNull();
        mfa.Enabled = true;
        resolve.Should().Throw<ConfigurationException>().WithMessage("*MfaSetupUrl*");
        mfa.MfaSetupUrl = "/chosen";
        resolve.Should().NotThrow();
        mfa.MfaLoginUrl.Should().Be("/verify");
    }

    [Theory]
    [DataInlineUnit(null, null)]
    [DataInlineUnit("/custom-login", null)]
    [DataInlineUnit(null, "/custom-logout")]
    [DataInlineUnit("/custom-login", "/custom-logout")]
    public void Mfa_Should_Fill_Only_Omitted_Paths_From_The_Application_Cookie(string? login, string? logout)
    {
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection();
        services.AddDrnHosting(new DrnProgramSwaggerOptions(), settings.Configuration);
        DrnPageConfigurator.Register<DrnPageOptionsTests>(services, pages =>
        {
            pages.MfaRedirection.LoginUrl.Should().Be("/sign-in");
            pages.MfaRedirection.LogoutUrl.Should().Be("/sign-out");
            pages.MfaRedirection.Enabled.Should().BeFalse();
            pages.AppPages = ["/account"];
            pages.MfaRedirection.Enabled = true;
            pages.MfaRedirection.MfaSetupUrl = "/setup";
            pages.MfaRedirection.MfaLoginUrl = "/challenge";
            pages.MfaRedirection.LoginUrl = login;
            pages.MfaRedirection.LogoutUrl = logout;
            pages.MfaRedirection.LoginUrl.Should().Be(login ?? "/sign-in");
            pages.MfaRedirection.LogoutUrl.Should().Be(logout ?? "/sign-out");
        });
        services.AddAuthentication().AddCookie(IdentityConstants.ApplicationScheme);
        services.ConfigureApplicationCookie(cookie =>
        {
            cookie.LoginPath = "/sign-in";
            cookie.LogoutPath = "/sign-out";
        });
        using var provider = services.BuildServiceProvider();

        var mfa = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value.MfaRedirection;
        mfa.LoginUrl.Should().Be(login ?? "/sign-in");
        mfa.LogoutUrl.Should().Be(logout ?? "/sign-out");
    }

    [Fact]
    public void Cookie_Paths_Alone_Should_Leave_Mfa_Navigation_Disabled()
    {
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection();
        services.AddDrnHosting(new DrnProgramSwaggerOptions(), settings.Configuration);
        services.AddAuthentication().AddCookie(IdentityConstants.ApplicationScheme, cookie =>
        {
            cookie.LoginPath = "/giriş";
            cookie.LogoutPath = "/sign out";
        });
        using var provider = services.BuildServiceProvider();

        var pages = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value;
        pages.AppPages.Should().BeEmpty();
        pages.MfaRedirection.LoginUrl.Should().Be("/giri%C5%9F");
        pages.MfaRedirection.LogoutUrl.Should().Be("/sign%20out");
        pages.MfaRedirection.HasMfaDestinations.Should().BeFalse();
        pages.MfaRedirection.Enabled.Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public void Mfa_Should_Require_Explicit_Paths_When_The_Application_Cookie_Is_Absent(bool nonCookieScheme)
    {
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection();
        services.AddDrnHosting(new DrnProgramSwaggerOptions(), settings.Configuration);
        var authentication = services.AddAuthentication().AddCookie("Other");
        if (nonCookieScheme) authentication.AddBearerToken(IdentityConstants.ApplicationScheme);
        services.Configure<DrnPageOptions>(pages =>
        {
            pages.AppPages = ["/account"];
            pages.MfaRedirection.Enabled = true;
            pages.MfaRedirection.MfaSetupUrl = "/setup";
            pages.MfaRedirection.MfaLoginUrl = "/challenge";
        });
        using var provider = services.BuildServiceProvider();

        Action resolve = () => _ = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value;
        resolve.Should().Throw<OptionsValidationException>().WithMessage("*LoginUrl*LogoutUrl*Identity.Application*");
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public void Disabled_Or_Fully_Configured_Navigation_Should_Not_Read_Cookie_Options(bool enabled)
    {
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection();
        services.AddDrnHosting(new DrnProgramSwaggerOptions(), settings.Configuration);
        services.AddAuthentication().AddCookie(IdentityConstants.ApplicationScheme,
            _ => throw new InvalidOperationException("Cookie options should remain lazy."));
        services.Configure<DrnPageOptions>(options =>
        {
            if (!enabled) return;
            options.AppPages = ["/account"];
            options.MfaRedirection.Enabled = true;
            options.MfaRedirection.LoginUrl = "/login";
            options.MfaRedirection.LogoutUrl = "/logout";
            options.MfaRedirection.MfaSetupUrl = "/setup";
            options.MfaRedirection.MfaLoginUrl = "/challenge";
        });
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IOptions<DrnPageOptions>>().Value.MfaRedirection.Enabled.Should().Be(enabled);
    }

    [Theory]
    [DataInlineUnit(null, null)]
    [DataInlineUnit("/setup", null)]
    [DataInlineUnit(null, "/challenge")]
    [DataInlineUnit(" ", "/challenge")]
    public void Mfa_Should_Reject_Incomplete_Navigation(string? setup, string? challenge)
    {
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection();
        services.AddDrnHosting(new DrnProgramSwaggerOptions(), settings.Configuration);
        services.Configure<DrnPageOptions>(pages =>
        {
            pages.MfaRedirection.Enabled = true;
            pages.MfaRedirection.MfaSetupUrl = setup;
            pages.MfaRedirection.MfaLoginUrl = challenge;
        });
        using var provider = services.BuildServiceProvider();

        Action resolve = () => _ = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value;
        resolve.Should().Throw<OptionsValidationException>().WithMessage("*MfaSetupUrl*MfaLoginUrl*");
    }

    [Theory]
    [DataInlineUnit("/sign-in", "*AppPages*")]
    [DataInlineUnit("//example.com", "*LoginUrl*")]
    public void Mfa_Should_Validate_Inferred_Paths_Before_Starting(string login, string error)
    {
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection();
        services.AddDrnHosting(new DrnProgramSwaggerOptions(), settings.Configuration);
        services.AddAuthentication().AddCookie(IdentityConstants.ApplicationScheme, cookie =>
        {
            cookie.LoginPath = login;
            cookie.LogoutPath = "/sign-out";
        });
        services.Configure<DrnPageOptions>(pages =>
        {
            pages.AppPages = ["/SIGN-IN", "/SIGN-OUT"];
            pages.MfaRedirection.Enabled = true;
            pages.MfaRedirection.MfaSetupUrl = "/setup";
            pages.MfaRedirection.MfaLoginUrl = "/challenge";
        });
        using var provider = services.BuildServiceProvider();

        Action resolve = () => _ = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value;
        resolve.Should().Throw<OptionsValidationException>().WithMessage(error);
    }

    [Theory]
    [DataInlineUnit("inbound-only", true)]
    [DataInlineUnit("same-page", true)]
    [DataInlineUnit("same-page-inbound-only", true)]
    [DataInlineUnit("area", true)]
    [DataInlineUnit("unknown-model", true)]
    [DataInlineUnit("non-page", true)]
    [DataInlineUnit("no-template", true)]
    [DataInlineUnit("post", false)]
    [DataInlineUnit("suppressed", false)]
    public void Inferred_Destination_Should_Check_All_Matching_Get_Endpoints(string scenario, bool conflict)
    {
        var services = new ServiceCollection();
        var setup = Page<EnableAuthenticator>("/Setup", "/enroll");
        var challenge = Page<LoginWith2Fa>("/Challenge", "");
        AddMvcPages(services, [setup, challenge]);
        DrnPageConfigurator.Register<DrnPageOptionsTests>(services, options => options.MfaRedirection.Enabled = true);
        using var provider = services.BuildServiceProvider();
        var metadata = scenario switch
        {
            "inbound-only" => new EndpointMetadataCollection(
                new CompiledPageActionDescriptor { RelativePath = "/Pages/Other.cshtml", ModelTypeInfo = typeof(PageModel).GetTypeInfo() },
                new SuppressLinkGenerationMetadata()),
            "same-page" => setup.Metadata,
            "same-page-inbound-only" => new EndpointMetadataCollection(
                setup.Metadata.GetRequiredMetadata<PageActionDescriptor>(), new SuppressLinkGenerationMetadata()),
            "area" => new EndpointMetadataCollection(new PageActionDescriptor { RelativePath = "/Areas/Admin/Pages/Other.cshtml" }),
            "unknown-model" => new EndpointMetadataCollection(new PageActionDescriptor { RelativePath = "/Pages/Unresolved.cshtml" }),
            "post" => new EndpointMetadataCollection(new HttpMethodMetadata([HttpMethods.Post])),
            "suppressed" => new EndpointMetadataCollection(new SuppressMatchingMetadata()),
            _ => new EndpointMetadataCollection()
        };
        var pattern = scenario == "no-template"
            ? RoutePatternFactory.Pattern(RoutePatternFactory.Segment(RoutePatternFactory.LiteralPart("enroll")))
            : RoutePatternFactory.Parse("ENROLL/");
        var competitor = new RouteEndpoint(_ => Task.CompletedTask, pattern, 0, metadata, "other");
        var navigation = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value.MfaRedirection;
        Action resolve = () => DrnPageConfigurator.ResolvePages(provider, [setup, challenge, competitor]);
        if (conflict)
        {
            resolve.Should().Throw<ConfigurationException>().WithMessage("*/enroll*MfaSetupUrl*");
            navigation.MfaSetupUrl.Should().BeNull();
            navigation.MfaSetupUrl = "/other-choice";
        }
        resolve.Should().NotThrow();
        navigation.MfaSetupUrl.Should().Be(conflict ? "/other-choice" : "/enroll");
        navigation.MfaLoginUrl.Should().Be("/");
    }

    [Fact]
    public void Parameterized_Alias_Should_Keep_The_Same_Pages_Static_Destination()
    {
        var services = new ServiceCollection();
        RouteEndpoint[] routes =
        [
            Page<EnableAuthenticator>("/Setup", "/enroll"),
            Page<EnableAuthenticator>("/Setup", "enroll/{tenant}"),
            Page<LoginWith2Fa>("/Challenge", "/verify")
        ];
        AddMvcPages(services, routes);
        DrnPageConfigurator.Register<DrnPageOptionsTests>(services, options => options.MfaRedirection.Enabled = true);
        using var provider = services.BuildServiceProvider();
        var navigation = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value.MfaRedirection;
        navigation.MfaSetupUrl.Should().Be("/enroll");

        DrnPageConfigurator.ResolvePages(provider, routes);

        navigation.MfaSetupUrl.Should().Be("/enroll");
    }

    [Fact]
    public void Duplicate_Raw_Selectors_Should_Name_The_Page_And_Route()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        var setup = Page<EnableAuthenticator>("/Setup", "/enroll");
        Action resolve = () => DrnPageConfigurator.ResolvePages(provider, [setup, setup]);
        resolve.Should().Throw<ConfigurationException>().WithMessage("*/Pages/Setup.cshtml*duplicate*/enroll*");
    }

    [Fact]
    public void Empty_Mvc_Inventory_Without_A_Generated_Root_Should_Not_Activate_The_View_Engine()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IRazorViewEngine>(_ => throw new InvalidOperationException("No pages require a view engine."));
        AddMvcPages(services, []);
        DrnPageConfigurator.Register<DrnPageOptionsTests>(services, _ => { });
        using var provider = services.BuildServiceProvider();
        var pages = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value;

        DrnPageConfigurator.ResolvePages(provider, []).Should().BeEmpty();
        pages.AppPages.Should().BeEmpty();
        pages.NotFoundPage.Should().BeNull();
        pages.MfaRedirection.MfaLoginUrl.Should().BeNull();
    }

    [Fact]
    public void Options_Lifetimes_Should_Keep_Explicit_Choices_And_Refresh_Unconfigured_Routes()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IRazorViewEngine>(_ => throw new InvalidOperationException("Compiled models need no view engine."));
        AddMvcPages(services, [Page<LoginWith2Fa>("/Verify", "/preview"), Page<NotFoundPageModel>("/Missing")]);
        var observed = new List<string?>();
        DrnPageConfigurator.Register<DrnPageOptionsTests>(services, options =>
        {
            observed.Add(options.MfaRedirection.MfaLoginUrl);
            options.NotFoundPage = null;
            options.AppPages = ["/account"];
        });
        services.Configure<DrnPageOptions>(options => options.MfaRedirection.MfaSetupUrl = "/configured");
        services.PostConfigure<DrnPageOptions>(options => options.MfaRedirection.MfaSetupUrl = "/post");
        using var provider = services.BuildServiceProvider();
        var early = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value;
        using var first = provider.CreateScope();
        var before = first.ServiceProvider.GetRequiredService<IOptionsSnapshot<DrnPageOptions>>().Value;
        DrnPageConfigurator.ResolvePages(provider, [Page<LoginWith2Fa>("/Verify", "/mapped"), Page<NotFoundPageModel>("/Missing")]);
        using var second = provider.CreateScope();
        var after = second.ServiceProvider.GetRequiredService<IOptionsSnapshot<DrnPageOptions>>().Value;
        var monitor = provider.GetRequiredService<IOptionsMonitor<DrnPageOptions>>().CurrentValue;

        observed.Should().Equal("/preview", "/preview", "/mapped", "/mapped");
        foreach (var options in new[] { early, before, after, monitor })
        {
            options.NotFoundPage.Should().BeNull();
            options.AppPages.Should().Equal("/account");
            options.MfaRedirection.MfaLoginUrl.Should().Be("/mapped");
            options.MfaRedirection.MfaSetupUrl.Should().Be("/post");
        }
    }

    private static void AddMvcPages(IServiceCollection services, RouteEndpoint[] pages)
    {
        var mvc = Substitute.For<IActionDescriptorCollectionProvider>();
        mvc.ActionDescriptors.Returns(new ActionDescriptorCollection(
            pages.Select(page => page.Metadata.GetRequiredMetadata<PageActionDescriptor>()).ToArray(), 0));
        services.AddSingleton(mvc);
    }

    private static RouteEndpoint Page<TModel>(string name, string route = "/custom-route") where TModel : PageModel =>
        new(_ => Task.CompletedTask, RoutePatternFactory.Parse(route), 0,
            new EndpointMetadataCollection(new CompiledPageActionDescriptor
            {
                AttributeRouteInfo = new() { Template = route },
                RelativePath = $"/Pages{name}.cshtml",
                ModelTypeInfo = typeof(TModel).GetTypeInfo()
            }), name);

    private sealed class CustomNotFoundModel : NotFoundPageModel;

    private abstract class GenericChallenge<TUser>(SignInManager<TUser> manager) : LoginWith2FaPageModel<TUser>(manager)
        where TUser : class
    {
        protected override string LoginPageName => "/login";
        protected override string LockoutPageName => "/locked";
        protected override string HomePageName => "/";
    }

    private sealed class IdentityChallenge(SignInManager<IdentityUser> manager) : GenericChallenge<IdentityUser>(manager);
}
