using System.Security;
using System.Text.Json;
using DRN.Framework.Hosting;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.DrnProgram.Configurators;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Extensions;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Scope;
using DRN.Test.Utils.Hosting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using NetEscapades.AspNetCore.SecurityHeaders.Infrastructure;
using NLog.Web;

namespace DRN.Test.Unit.Tests.Framework.Hosting.DrnProgram;

public class DrnProgramBaseCompositionTests
{
    [Fact]
    public void NLogOptions_Should_Isolate_Mutations_Between_Program_Types()
    {
        var first = DefaultsProgram.LoggingOptions;
        var second = SecurityProgram.LoggingOptions;
        first.Should().NotBeSameAs(second);
        first.ReplaceLoggerFactory.Should().BeFalse();
        first.RemoveLoggerFactoryFilter.Should().BeFalse();
        first.ShutdownOnDispose.Should().BeTrue();
        second.ReplaceLoggerFactory.Should().BeFalse();
        second.RemoveLoggerFactoryFilter.Should().BeFalse();

        try
        {
            first.ReplaceLoggerFactory = true;
            first.RemoveLoggerFactoryFilter = true;

            DefaultsProgram.LoggingOptions.Should().BeSameAs(first);
            second.ReplaceLoggerFactory.Should().BeFalse();
            second.RemoveLoggerFactoryFilter.Should().BeFalse();
        }
        finally
        {
            first.ReplaceLoggerFactory = false;
            first.RemoveLoggerFactoryFilter = false;
        }
    }

    [Fact]
    public async Task CreateApplicationBuilder_Should_Skip_ConfigureLoggingBuilder_When_ConfigureLogging_Is_False()
    {
        var state = new LoggingProbeState();
        LoggingProbeProgram.CurrentState.Value = state;
        try
        {
            using var configuration = new ConfigurationManager();
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Environment"] = "Development",
                ["NexusAppSettings:AppId"] = "0",
                ["NexusAppSettings:AppInstanceId"] = "0",
                ["NLog:throwConfigExceptions"] = "true",
                ["NLog:targets:broken:type"] = "NonExistentTarget"
            });
            using var settings = new AppSettings(configuration);

            var skipped = await DrnProgramBase<LoggingProbeProgram>.CreateApplicationBuilder(
                [], settings, new ScopedLog(settings), configureLogging: false);
            try
            {
                state.ConfigureLoggingCalls.Should().Be(0);
                skipped.Builder.Services.Where(descriptor => descriptor.ServiceType == typeof(ILoggerProvider)).Should().BeEmpty();
            }
            finally
            {
                skipped.DisposeUnbuilt();
            }

            var directSkipped = await DrnProgramBase<DirectLoggingProbeProgram>.CreateApplicationBuilder(
                [], settings, new ScopedLog(settings), configureLogging: false);
            try
            {
                directSkipped.Builder.Services.Where(descriptor => descriptor.ServiceType == typeof(ILoggerProvider)).Should().BeEmpty();
            }
            finally
            {
                directSkipped.DisposeUnbuilt();
            }

            var enabled = await DrnProgramBase<LoggingProbeProgram>.CreateApplicationBuilder(
                [], settings, new ScopedLog(settings), configureLogging: true);
            try
            {
                state.ConfigureLoggingCalls.Should().Be(1);
            }
            finally
            {
                enabled.DisposeUnbuilt();
            }
        }
        finally
        {
            LoggingProbeProgram.CurrentState.Value = null;
        }
    }

    [Fact]
    public async Task Unbuilt_Setup_Should_Retain_Original_Roots_And_Dispose_A_Shared_Replacement_Once()
    {
        using var settings = SettingsProvider.Development();
        var replacement = Substitute.For<IFileProvider, IDisposable>();
        var setup = await DirectLoggingProbeProgram.CreateApplicationBuilder([], settings, Substitute.For<IScopedLog>(), builder =>
        {
            builder.Environment.ContentRootFileProvider = replacement;
            builder.Environment.WebRootFileProvider = replacement;
        }, configureLogging: false);

        setup.DisposeUnbuilt();

        setup.InitialContentRootProvider.Should().BeSameAs(setup.Program.OriginalContentRoot);
        setup.InitialWebRootProvider.Should().BeSameAs(setup.Program.OriginalWebRoot);
        ((IDisposable)replacement).Received(1).Dispose();
    }

    [Fact]
    public async Task Host_Logging_Should_Defer_Configuration_And_Shut_Down_Its_Isolated_Factory()
    {
        using var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Environment"] = "Development",
            ["NexusAppSettings:AppId"] = "0",
            ["NexusAppSettings:AppInstanceId"] = "0",
            ["NLog:throwConfigExceptions"] = "true",
            ["NLog:targets:probe:type"] = "NonExistentTarget"
        });
        using var settings = new AppSettings(configuration);
        var setup = await DrnProgramBase<DirectLoggingProbeProgram>.CreateApplicationBuilder(
            [], settings, new ScopedLog(settings));
        setup.DisposeUnbuilt();

        configuration["NLog:targets:probe:type"] = "Null";
        var services = new ServiceCollection();
        services.AddLogging(logging => DrnNLogConfigurator.ConfigureLoggingBuilder(settings, logging, "NLog",
            DrnNLogConfigurator.CreateDefaultOptions()));
        NLog.LogFactory factory;
        await using (var provider = services.BuildServiceProvider())
        {
            factory = provider.GetServices<ILoggerProvider>().OfType<NLog.Extensions.Logging.NLogLoggerProvider>().Single().LogFactory;
            factory.Configuration.Should().NotBeNull();
        }
        factory.Configuration.Should().BeNull();
    }

    [Fact]
    public void NLogSectionName_Should_Remain_A_Public_Inherited_Constant()
    {
        const string baseSection = DrnProgramBase<DefaultsProgram>.NlogConfigSectionName;
        const string inheritedSection = DefaultsProgram.NlogConfigSectionName;

        baseSection.Should().Be("NLog");
        inheritedSection.Should().Be(baseSection);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public void IdentityRenewal_Should_Defer_And_Honor_DrnIdentityOptions_Renewal_Hook(bool renewalEnabled)
    {
        var program = new DefaultsProgram { RenewalEnabled = renewalEnabled };
        var claims = new AuthenticationClaimConfig { Subject = new("uid") };
        var services = new ServiceCollection();
        services.AddSingleton(claims);
        program.RegisterIdentity(services);
        using var provider = services.BuildServiceProvider();

        program.RenewalCalls.Should().Be(0);
        var options = provider.GetRequiredService<IOptions<SecurityStampValidatorOptions>>().Value;

        if (renewalEnabled)
        {
            program.RenewalCalls.Should().Be(1);
            program.RenewalClaims.Should().BeSameAs(claims);
            options.ValidationInterval.Should().Be(TimeSpan.FromMinutes(7));
            options.OnRefreshingPrincipal.Should().NotBeNull();
        }
        else
        {
            program.RenewalCalls.Should().Be(0);
            options.OnRefreshingPrincipal.Should().BeNull();
        }
    }

    [Fact]
    public void Application_Cookie_Defaults_Should_Respect_Identity_And_Host_Overrides_And_Leave_Other_Schemes_Alone()
    {
        using var settings = SettingsProvider.Development(new { ApplicationName = "Sample" });
        var services = new ServiceCollection();
        services.AddSingleton<IAppSettings>(settings);
        services.AddDrnIdentity<IdentityUser>(identity => identity.ApplicationCookie.Configure = cookie =>
        {
            cookie.ExpireTimeSpan.Should().Be(TimeSpan.FromHours(24));
            cookie.Cookie.SameSite.Should().Be(Microsoft.AspNetCore.Http.SameSiteMode.Strict);
            cookie.Cookie.Name.Should().Be(settings.GetAppSpecificName("Identity"));
            cookie.Cookie.Name = "custom";
            cookie.LoginPath = "/login";
            cookie.SlidingExpiration = false;
        });
        services.ConfigureApplicationCookie(cookie =>
        {
            cookie.LoginPath = "/sign-in";
            cookie.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax;
            cookie.ExpireTimeSpan = TimeSpan.FromMinutes(30);
        });
        using var provider = services.BuildServiceProvider();
        var cookies = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>();
        var application = cookies.Get(IdentityConstants.ApplicationScheme);

        application.Cookie.Name.Should().Be("custom");
        application.Cookie.SameSite.Should().Be(Microsoft.AspNetCore.Http.SameSiteMode.Lax);
        application.LoginPath.Value.Should().Be("/sign-in");
        application.ExpireTimeSpan.Should().Be(TimeSpan.FromMinutes(30));
        application.SlidingExpiration.Should().BeFalse();
        application.Events.Should().BeOfType<IdentityApplicationCookieEvents>().Which.EnforceFixedMfaDeadline.Should().BeTrue();
        var external = cookies.Get(IdentityConstants.ExternalScheme);
        external.Cookie.Name.Should().Be(IdentityConstants.ExternalScheme);
        external.ExpireTimeSpan.Should().Be(TimeSpan.FromMinutes(5));
    }

    [Theory]
    [DataInlineUnit("", "__Host-")]
    [DataInlineUnit("/gateway", "")]
    public async Task Production_Should_Prefix_Only_Root_Identity_Cookies(string pathBase, string prefix)
    {
        var host = Substitute.For<IHostEnvironment>();
        host.EnvironmentName.Returns(Environments.Production);
        var services = new ServiceCollection();
        services.AddSingleton(host);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddDrnIdentity<IdentityUser>();
        await using var provider = services.BuildServiceProvider();

        await AssertIdentityCookieRoundTripAsync(
            provider,
            requestScheme: "https",
            pathBase: pathBase,
            expectedName: options => prefix + options.Cookie.Name,
            expectedPath: pathBase.Length == 0 ? "/" : pathBase,
            expectedSecure: true);
    }

    [Theory]
    [DataInlineUnit("http", CookieSecurePolicy.None, null, null, null, false, false)]
    [DataInlineUnit("https", CookieSecurePolicy.None, null, null, null, false, false)]
    [DataInlineUnit("http", CookieSecurePolicy.SameAsRequest, null, null, null, false, false)]
    [DataInlineUnit("https", CookieSecurePolicy.SameAsRequest, null, null, null, true, true)]
    [DataInlineUnit("https", CookieSecurePolicy.Always, "__Secure-Custom", null, null, false, true)]
    [DataInlineUnit("https", CookieSecurePolicy.Always, "__secure-Custom", null, null, false, true)]
    [DataInlineUnit("https", CookieSecurePolicy.Always, "__Host-Custom", null, null, false, true)]
    [DataInlineUnit("https", CookieSecurePolicy.Always, "__host-Custom", null, null, false, true)]
    [DataInlineUnit("https", CookieSecurePolicy.Always, null, "example.test", null, false, true)]
    [DataInlineUnit("https", CookieSecurePolicy.Always, null, null, "/app", false, true)]
    [DataInlineUnit("https", CookieSecurePolicy.Always, null, null, "", true, true)]
    public async Task Production_Host_Cookie_Manager_Should_Enforce_Rfc6265bis_Preconditions_Consistently(
        string requestScheme, CookieSecurePolicy securePolicy, string? cookieName, string? domain, string? path,
        bool expectHostPrefix, bool expectSecure)
    {
        var host = Substitute.For<IHostEnvironment>();
        host.EnvironmentName.Returns(Environments.Production);
        var services = new ServiceCollection();
        services.AddSingleton(host);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddDrnIdentity<IdentityUser>(identity => identity.ApplicationCookie.Configure = ConfigureCookie);
        services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme, ConfigureCookie);
        services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorRememberMeScheme, ConfigureCookie);
        await using var provider = services.BuildServiceProvider();

        await AssertIdentityCookieRoundTripAsync(
            provider,
            requestScheme: requestScheme,
            pathBase: string.Empty,
            expectedName: options => expectHostPrefix ? $"__Host-{options.Cookie.Name}" : options.Cookie.Name!,
            expectedPath: null,
            expectedSecure: expectSecure);

        void ConfigureCookie(CookieAuthenticationOptions cookie)
        {
            cookie.Cookie.SecurePolicy = securePolicy;
            if (cookieName != null) cookie.Cookie.Name = cookieName;
            if (domain != null) cookie.Cookie.Domain = domain;
            if (path != null) cookie.Cookie.Path = path;
        }
    }

    private static async Task AssertIdentityCookieRoundTripAsync(
        IServiceProvider provider,
        string requestScheme,
        string pathBase,
        Func<CookieAuthenticationOptions, string> expectedName,
        string? expectedPath,
        bool expectedSecure)
    {
        var monitor = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>();
        string[] schemes =
        [
            IdentityConstants.ApplicationScheme,
            IdentityConstants.TwoFactorUserIdScheme,
            IdentityConstants.TwoFactorRememberMeScheme
        ];

        foreach (var scheme in schemes)
        {
            using var scope = provider.CreateScope();
            var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Request.Scheme = requestScheme;
            if (!string.IsNullOrEmpty(pathBase))
                http.Request.PathBase = pathBase;
            var options = monitor.Get(scheme);

            await http.SignInAsync(scheme, new ClaimsPrincipal(new ClaimsIdentity(scheme)));

            var issued = SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.Single()!);
            var cookieName = expectedName(options);
            issued.Name.Value.Should().Be(cookieName);
            if (expectedPath != null)
                issued.Path.Value.Should().Be(expectedPath);
            issued.Secure.Should().Be(expectedSecure);
            http.Request.Headers.Cookie = $"{issued.Name}={issued.Value}";
            options.CookieManager!.GetRequestCookie(http, options.Cookie.Name!).Should().Be(issued.Value.Value);

            http.Response.Headers.Remove(HeaderNames.SetCookie);
            await http.SignOutAsync(scheme);
            var deleted = SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.Single()!);
            deleted.Name.Value.Should().Be(cookieName);
            deleted.Value.Value.Should().BeEmpty();
            deleted.Secure.Should().Be(expectedSecure);
        }
    }

    [Fact]
    public async Task Production_Host_Cookie_Manager_Should_Reject_Incompatible_Per_Call_Overrides()
    {
        var host = Substitute.For<IHostEnvironment>();
        host.EnvironmentName.Returns(Environments.Production);
        var services = new ServiceCollection();
        services.AddSingleton(host);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddDrnIdentity<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var manager = options.CookieManager!;
        CookieOptions[] violatingOptions =
        [
            new() { Secure = false, Path = "/" },
            new() { Secure = true, Path = "/sub" },
            new() { Secure = true, Path = null },
            new() { Secure = true, Path = "/", Domain = "example.test" }
        ];

        foreach (var violating in violatingOptions)
        {
            var http = new DefaultHttpContext();
            http.Request.Scheme = "https";
            Action append = () => manager.AppendResponseCookie(http, "DirectCookie", "val", violating);
            Action delete = () => manager.DeleteCookie(http, "DirectCookie", violating);
            append.Should().Throw<ConfigurationException>().WithMessage("*__Host-*");
            delete.Should().Throw<ConfigurationException>().WithMessage("*__Host-*");
            http.Response.Headers.SetCookie.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Unicode_Application_Names_Should_Allow_Sign_In_And_Keep_Cookie_Names_Distinct()
    {
        using var settings = SettingsProvider.Development(new { ApplicationName = "Café" });
        var services = new ServiceCollection();
        services.AddSingleton<IAppSettings>(settings);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        DrnSecurityConfigurator.AddAntiforgery(services, settings);
        services.AddDrnIdentity<IdentityUser>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var scheme = IdentityConstants.ApplicationScheme;

        await http.SignInAsync(scheme, new ClaimsPrincipal(new ClaimsIdentity(scheme)));

        var issued = SetCookieHeaderValue.Parse(http.Response.Headers.SetCookie.Single()!);
        var recreated = provider.GetRequiredService<IOptionsFactory<CookieAuthenticationOptions>>().Create(scheme);
        issued.SameSite.Should().Be(Microsoft.Net.Http.Headers.SameSiteMode.Strict);
        issued.Name.Value.Should().Be(recreated.Cookie.Name);
        recreated.ClaimsIssuer.Should().Be("Café");
        using var other = SettingsProvider.Development(new { ApplicationName = "Cafè" });
        issued.Name.Value.Should().NotBe(other.GetCookieName("Identity"));

        var policy = new CookiePolicyOptions();
        DrnSecurityConfigurator.ConfigureCookiePolicy(policy, settings);
        var localization = new RequestLocalizationOptions();
        DrnRequestConfigurator.ConfigureRequestLocalizationOptions(settings)(localization);
        string?[] names =
        [
            issued.Name.Value,
            provider.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.Name,
            policy.ConsentCookie.Name,
            localization.RequestCultureProviders.OfType<CookieRequestCultureProvider>().Single().CookieName
        ];
        names.Should().Equal(settings.GetCookieName("Identity"), settings.GetCookieName("Antiforgery"),
            settings.GetCookieName("CookieConsent"), settings.GetCookieName("Culture"));
        names.Should().OnlyHaveUniqueItems();
        names.Should().AllSatisfy(name => name.Should().MatchRegex("^[A-Za-z0-9_.-]+$"));
    }

    [Fact]
    public void Identity_Should_Reject_An_Authenticator_Provider_Name_Already_In_Use()
    {
        var services = new ServiceCollection();
        services.AddDrnIdentityApiEndpoints<IdentityUser>(options =>
            options.Tokens.AuthenticatorTokenProvider = TokenOptions.DefaultEmailProvider);
        using var provider = services.BuildServiceProvider();

        Action resolve = () => _ = provider.GetRequiredService<IOptions<IdentityOptions>>().Value;
        resolve.Should().ThrowExactly<ConfigurationException>().WithMessage("*authenticator provider name*");
    }

    [Fact]
    public void AddDrnIdentity_Should_Apply_Host_And_Registration_Options_Once_And_Enforce_Secure_Defaults()
    {
        var services = new ServiceCollection();
        var hostCalls = 0;
        var registrationCalls = 0;
        services.Configure<DrnIdentityOptions>(options =>
        {
            hostCalls++;
            options.EmailConfirmation.Subject = "Confirm your account";
        });
        services.AddDrnIdentity<IdentityUser>(options =>
        {
            registrationCalls++;
            options.ConfigureIdentity = identity => identity.Password.RequiredLength = 12;
        });
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<IdentityOptions>>().Value;
        options.SignIn.RequireConfirmedEmail.Should().BeTrue();
        options.User.RequireUniqueEmail.Should().BeTrue();
        options.Password.RequiredLength.Should().Be(12);
        provider.GetRequiredService<IOptions<IdentityConfirmationOptions>>().Value.Subject.Should().Be("Confirm your account");
        provider.GetRequiredService<IOptions<AuthorizationOptions>>().Value.GetPolicy(IdentityMfaPolicy.Enrollment)
            .Should().NotBeNull();
        provider.GetRequiredService<IOptions<SecurityStampValidatorOptions>>().Value.OnRefreshingPrincipal.Should().NotBeNull();
        var events = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme).Events;
        events.Should().BeOfType<IdentityApplicationCookieEvents>().Which.EnforceFixedMfaDeadline.Should().BeTrue();
        hostCalls.Should().Be(1);
        registrationCalls.Should().Be(1);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Standalone_Identity_Should_Restrict_Pending_Accounts_To_Their_Own_Policy(bool mandatory)
    {
        var services = new ServiceCollection();
        services.AddDrnIdentity<IdentityUser>();
        services.AddAuthorization(options =>
        {
            options.AddPolicy("members", policy => policy.RequireRole("member"));
            if (mandatory) return;
            options.DefaultPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            options.FallbackPolicy = options.DefaultPolicy;
        });
        using var provider = services.BuildServiceProvider();
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var policies = provider.GetRequiredService<IAuthorizationPolicyProvider>();
        var ordinary = await policies.GetDefaultPolicyAsync();
        var fallback = await policies.GetFallbackPolicyAsync();
        var role = new AuthorizationPolicyBuilder().RequireRole("member").Build();
        var identity = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "account"), new Claim(ClaimTypes.Role, "member")
        ], IdentityConstants.ApplicationScheme);
        var user = new ClaimsPrincipal(identity);
        (await authorization.AuthorizeAsync(user, null, ordinary)).Succeeded.Should().Be(!mandatory);
        foreach (var state in new[] { MfaClaimValues.MfaInProgress, MfaClaimValues.MfaSetupRequired })
        {
            var pending = new Claim(ClaimTypes.AuthenticationMethod, state);
            identity.AddClaim(pending);
            (await authorization.AuthorizeAsync(user, null, ordinary)).Succeeded.Should().BeFalse();
            (await authorization.AuthorizeAsync(user, null, fallback!)).Succeeded.Should().BeFalse();
            (await authorization.AuthorizeAsync(user, null, role)).Succeeded.Should().BeFalse();
            (await authorization.AuthorizeAsync(user, null, "members")).Succeeded.Should().BeFalse();
            (await authorization.AuthorizeAsync(user, null, IdentityMfaPolicy.Challenge)).Succeeded.Should()
                .Be(state == MfaClaimValues.MfaInProgress);
            (await authorization.AuthorizeAsync(user, null, IdentityMfaPolicy.Enrollment)).Succeeded.Should()
                .Be(state == MfaClaimValues.MfaSetupRequired);
            identity.RemoveClaim(identity.FindFirst(ClaimTypes.AuthenticationMethod)!);
        }
        identity.AddClaim(new Claim("amr", "mfa"));
        (await authorization.AuthorizeAsync(user, null, "members")).Succeeded.Should().BeTrue();
    }

    [Theory]
    [DataInlineUnit(false, false)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, true)]
    public void Lower_Level_Identity_Registration_Should_Allow_Explicit_Policies(bool confirmedEmail, bool mfaPolicies)
    {
        var services = new ServiceCollection();
        services.AddDrnIdentityApiEndpoints<IdentityUser>();
        if (confirmedEmail)
            services.AddConfirmedEmailAuthentication<IdentityUser>();
        if (mfaPolicies)
            services.AddDrnIdentityMfaPolicies("Custom.ApiScheme");
        using var provider = services.BuildServiceProvider();

        var identity = provider.GetRequiredService<IOptions<IdentityOptions>>().Value;
        identity.User.RequireUniqueEmail.Should().BeTrue();
        identity.SignIn.RequireConfirmedEmail.Should().Be(confirmedEmail);
        var policy = provider.GetRequiredService<IOptions<AuthorizationOptions>>().Value.GetPolicy(IdentityMfaPolicy.Enrollment);
        if (mfaPolicies)
            policy!.AuthenticationSchemes.Should().Equal("Custom.ApiScheme");
        else
            policy.Should().BeNull();
        var cookie = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);
        cookie.ExpireTimeSpan.Should().Be(new CookieAuthenticationOptions().ExpireTimeSpan);
        (cookie.Events is IdentityApplicationCookieEvents).Should().Be(confirmedEmail || mfaPolicies);
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public void Both_Identity_Registrations_Should_Reject_Nonunique_Email(bool fullRegistration)
    {
        var services = new ServiceCollection();
        if (fullRegistration)
            services.AddDrnIdentity<IdentityUser>();
        else
            services.AddDrnIdentityApiEndpoints<IdentityUser>();
        services.PostConfigure<IdentityOptions>(identity => identity.User.RequireUniqueEmail = false);
        using var provider = services.BuildServiceProvider();

        Action resolve = () => _ = provider.GetRequiredService<IOptions<IdentityOptions>>().Value;
        resolve.Should().Throw<OptionsValidationException>().WithMessage("*unique email*");
    }

    [Fact]
    public async Task ValidateEndpoints_Should_Reject_Missing_Configured_Pages_And_Incompatible_Models_And_Accept_Valid_Pages()
    {
        Func<Task> missingErrorPage = () => RunValidateEndpointsAsync<MissingErrorPageProgram>();
        await missingErrorPage.Should().ThrowAsync<ConfigurationException>()
            .WithMessage($"*{nameof(DrnPageOptions.ServerErrorPage)}*'/Missing/Error'*could not be found*");

        var nonIdentityConfirmPage = () => RunValidateEndpointsAsync<MissingConfirmationPageProgram>(registerIdentityQueue: false);
        await nonIdentityConfirmPage.Should().NotThrowAsync();

        Func<Task> missingConfirmPage = () => RunValidateEndpointsAsync<MissingConfirmationPageProgram>(registerIdentityQueue: true);
        await missingConfirmPage.Should().ThrowAsync<ConfigurationException>()
            .WithMessage("*Confirmation.ResultPage*'/Missing/Confirm'*could not be found*");

        var wrongModelEndpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/WrongModel"), 0,
            new EndpointMetadataCollection(new CompiledPageActionDescriptor
            {
                RelativePath = "/Pages/WrongModel.cshtml",
                ModelTypeInfo = typeof(BadRequestPageModel).GetTypeInfo()
            }), "WrongModel");
        Func<Task> incompatibleModel = () => RunValidateEndpointsAsync<IncompatiblePageModelProgram>(false, wrongModelEndpoint);
        await incompatibleModel.Should().ThrowAsync<ConfigurationException>()
            .WithMessage($"*{nameof(DrnPageOptions.NotFoundPage)}*{nameof(BadRequestPageModel)}*{nameof(NotFoundPageModel)}*");

        var validEndpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/GoodNotFound"), 0,
            new EndpointMetadataCollection(new CompiledPageActionDescriptor
            {
                RelativePath = "/Pages/GoodNotFound.cshtml",
                ModelTypeInfo = typeof(NotFoundPageModel).GetTypeInfo()
            }), "GoodNotFound");
        Func<Task> validPage = () => RunValidateEndpointsAsync<ValidPageModelProgram>(false, validEndpoint);
        await validPage.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Same_Program_Should_Validate_And_Publish_Only_The_Current_Hosts_Pages()
    {
        var descriptor = new CompiledPageActionDescriptor
        {
            RelativePath = "/Pages/GoodNotFound.cshtml",
            ModelTypeInfo = typeof(NotFoundPageModel).GetTypeInfo()
        };
        Func<Task> missing = () => RunValidateEndpointsAsync<ValidPageModelProgram>();
        await missing.Should().ThrowAsync<ConfigurationException>().WithMessage("*/GoodNotFound*");
        foreach (var route in new[] { "/first", "/second" })
        {
            var endpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse(route), 0,
                new EndpointMetadataCollection(descriptor), route);
            await RunValidateEndpointsAsync<ValidPageModelProgram>(false, endpoint);
        }
        await missing.Should().ThrowAsync<ConfigurationException>().WithMessage("*/GoodNotFound*");
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Failing_Custom_DrnStartupCheck_Should_Abort_Startup_Validation(bool sharedRoot)
    {
        using var settings = SettingsProvider.Development(new
        {
            DrnDevelopmentSettings = new { TemporaryApplication = true }
        });
        var probe = new ProgramActionsProbe();
        probe.ReleaseAll();
        var check = new FailingStartupCheck();
        var webRoot = Substitute.For<IFileProvider, IDisposable>();
        Func<Task> run = () => ProgramActionsTestProgram.CreateApplicationAsync(
            ["--Environment=Development"], settings, Substitute.For<IScopedLog>(), builder =>
            {
                probe.ConfigureBuilder(builder);
                builder.Environment.WebRootFileProvider = webRoot;
                builder.Services.AddSingleton<IDrnStartupCheck>(services =>
                {
                    if (sharedRoot) services.GetRequiredService<IHostEnvironment>().ContentRootFileProvider = webRoot;
                    return check;
                });
            });

        await run.Should().ThrowAsync<ConfigurationException>().WithMessage("Custom startup check failed.");
        probe.Events.Should().Contain("services:end").And.NotContain("hook:2:start");
        check.Disposed.Should().BeTrue();
        ((IDisposable)webRoot).Received(1).Dispose();
    }

    [Fact]
    public void AddDrnHosting_Should_Register_HttpContextAccessor_Without_Identity()
    {
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection();
        services.AddDrnHosting(new DrnProgramSwaggerOptions { AddSwagger = false }, settings.Configuration);
        using var provider = services.BuildServiceProvider();

        provider.GetService<IHttpContextAccessor>().Should().NotBeNull();
    }

    [Theory]
    [DataInlineUnit(false, null, true)]
    [DataInlineUnit(false, "/login", true)]
    [DataInlineUnit(false, "relative", false)]
    [DataInlineUnit(true, null, false)]
    [DataInlineUnit(true, "/LOGIN", false)]
    [DataInlineUnit(true, "/log%69n", false)]
    [DataInlineUnit(true, "/Logout", false)]
    [DataInlineUnit(true, "/page?x=1", false)]
    [DataInlineUnit(true, "/page#section", false)]
    [DataInlineUnit(true, "//example.com", false)]
    [DataInlineUnit(true, "/", true)]
    public void AppPages_Should_Require_An_Eligible_Path_Only_For_Mfa_Navigation(bool enableNavigation, string? path, bool valid)
    {
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection();
        services.AddDrnHosting(new DrnProgramSwaggerOptions(), settings.Configuration);
        services.Configure<DrnPageOptions>(options =>
        {
            if (path != null)
                options.AppPages = [path];
            if (enableNavigation)
            {
                options.MfaRedirection.Enabled = true;
                options.MfaRedirection.MfaSetupUrl = "/setup";
                options.MfaRedirection.MfaLoginUrl = "/challenge";
                options.MfaRedirection.LoginUrl = "~/login?source=app";
                options.MfaRedirection.LogoutUrl = "/logout#done";
            }
        });
        using var provider = services.BuildServiceProvider();

        Action resolve = () => _ = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value;
        if (valid)
            resolve.Should().NotThrow();
        else
            resolve.Should().Throw<OptionsValidationException>().WithMessage("*AppPages*");
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task SecurityStampRenewal_Without_A_Callback_Should_Keep_Only_Issued_Evidence(bool customTarget)
    {
        var current = Account("user");
        current.AddClaim(new Claim("amr", "pwd"));
        var renewed = customTarget ? new MutatingIdentity(current) : Account("user");
        renewed.AddClaim(new Claim("amr", "mfa"));
        var options = new SecurityStampValidatorOptions();
        DefaultsProgram.ConfigureRenewal(options);

        await options.OnRefreshingPrincipal!(new SecurityStampRefreshingPrincipalContext
        {
            CurrentPrincipal = new ClaimsPrincipal(current),
            NewPrincipal = new ClaimsPrincipal(renewed)
        });

        current.FindFirst("amr")!.Value.Should().Be(customTarget ? "mfa" : "pwd");
        renewed.FindAll("amr").Should().ContainSingle().Which.Value.Should().Be("pwd");
    }

    private sealed class MutatingIdentity(ClaimsIdentity issued) : ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user")], "test")
    {
        public override void RemoveClaim(Claim? claim)
        {
            base.RemoveClaim(claim);
            issued.RemoveClaim(issued.FindFirst("amr")!);
            issued.AddClaim(new Claim("amr", "mfa"));
        }
    }

    [Theory]
    [DataInlineUnit("mfa")]
    [DataInlineUnit("pwd")]
    public async Task SecurityStampRenewal_Should_Await_Previous_Callback_And_Preserve_Original_Evidence(string originalAmr)
    {
        var current = Account("user");
        current.AddClaim(new Claim("amr", originalAmr));
        current.AddClaim(new Claim("auth_time", "1700000000", ClaimValueTypes.Integer64));
        var renewed = Account("user");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = false;
        var options = new SecurityStampValidatorOptions
        {
            OnRefreshingPrincipal = async context =>
            {
                entered = true;
                // The wrapper must already have cloned this evidence.
                current.RemoveClaim(current.FindFirst("amr")!);
                current.RemoveClaim(current.FindFirst("auth_time")!);
                current.AddClaim(new Claim("amr", originalAmr == "mfa" ? "pwd" : "mfa"));
                current.AddClaim(new Claim("auth_time", "1800000000", ClaimValueTypes.Integer64));
                await release.Task;
                context.NewPrincipal = new ClaimsPrincipal(renewed);
            }
        };
        DefaultsProgram.ConfigureRenewal(options);
        var context = new SecurityStampRefreshingPrincipalContext
        {
            CurrentPrincipal = new ClaimsPrincipal(current),
            NewPrincipal = new ClaimsPrincipal(Account("discarded-by-callback"))
        };

        var refreshing = options.OnRefreshingPrincipal!(context);
        try
        {
            entered.Should().BeTrue();
            refreshing.IsCompleted.Should().BeFalse();
            renewed.FindAll("amr").Should().BeEmpty();
        }
        finally
        {
            release.SetResult();
            await refreshing;
        }

        context.NewPrincipal!.Identity.Should().BeSameAs(renewed);
        renewed.FindAll("amr").Should().ContainSingle().Which.Value.Should().Be(originalAmr);
        renewed.FindAll("auth_time").Should().ContainSingle().Which.Value.Should().Be("1700000000");
    }

    [Theory]
    [DataInlineUnit("missing-original")]
    [DataInlineUnit("missing-renewed")]
    [DataInlineUnit("conflicting-account")]
    [DataInlineUnit("anonymous-renewed")]
    public async Task SecurityStampRenewal_Should_Reject_Invalid_Renewed_Principals(string scenario)
    {
        var calls = 0;
        var options = new SecurityStampValidatorOptions
        {
            OnRefreshingPrincipal = context =>
            {
                calls++;
                context.NewPrincipal = scenario == "missing-renewed" ? null! : new ClaimsPrincipal(
                    Account(scenario == "conflicting-account" ? "other" : "user", scenario != "anonymous-renewed"));
                return Task.CompletedTask;
            }
        };
        DefaultsProgram.ConfigureRenewal(options);
        var context = new SecurityStampRefreshingPrincipalContext
        {
            CurrentPrincipal = scenario == "missing-original" ? null! : new ClaimsPrincipal(Account("user")),
            NewPrincipal = new ClaimsPrincipal(Account("user"))
        };

        Func<Task> act = () => options.OnRefreshingPrincipal!(context);

        await act.Should().ThrowAsync<SecurityException>();
        calls.Should().Be(scenario == "missing-original" ? 0 : 1);
    }

    [Fact]
    public async Task SecurityStampRenewal_Should_Propagate_Previous_Callback_Failure_Without_Preserving_Evidence()
    {
        var original = Account("user");
        original.AddClaim(new Claim("amr", "mfa"));
        var renewed = Account("user");
        var failure = new InvalidOperationException("consumer renewal failure");
        var options = new SecurityStampValidatorOptions { OnRefreshingPrincipal = _ => Task.FromException(failure) };
        DefaultsProgram.ConfigureRenewal(options);
        var context = new SecurityStampRefreshingPrincipalContext
        {
            CurrentPrincipal = new ClaimsPrincipal(original), NewPrincipal = new ClaimsPrincipal(renewed)
        };

        Func<Task> act = () => options.OnRefreshingPrincipal!(context);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        renewed.FindAll("amr").Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public void MvcBuilder_Should_Preserve_Existing_Parts_And_Avoid_Duplicating_The_Program_Assembly(bool alreadyPresent)
    {
        var services = new ServiceCollection();
        var mvc = services.AddControllers();
        mvc.PartManager.ApplicationParts.Clear();
        var existing = new AssemblyPart(typeof(DrnProgramBase<>).Assembly);
        mvc.PartManager.ApplicationParts.Add(existing);
        if (alreadyPresent)
            mvc.AddApplicationPart(typeof(DefaultsProgram).Assembly);

        new DefaultsProgram().ConfigureMvc(mvc);

        mvc.PartManager.ApplicationParts.Should().Contain(existing);
        mvc.PartManager.ApplicationParts.OfType<AssemblyPart>()
            .Should().ContainSingle(part => part.Assembly == typeof(DefaultsProgram).Assembly);
    }

    [Fact]
    public void MvcBuilder_Should_Apply_HtmlSafe_Json_Defaults()
    {
        var services = new ServiceCollection();
        new DefaultsProgram().ConfigureMvc(services.AddControllers());
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<Microsoft.AspNetCore.Mvc.JsonOptions>>().Value;
        const string content = "<script>alert('x') & more</script>";

        var json = JsonSerializer.Serialize(new { HtmlContent = content }, options.JsonSerializerOptions);

        json.Should().Contain("\"htmlContent\":").And.Contain("\\u003C").And.Contain("\\u003E")
            .And.Contain("\\u0026").And.Contain("\\u0027");
        json.Should().NotContain("<").And.NotContain(">").And.NotContain("&").And.NotContain("'");
        using var document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("htmlContent").GetString().Should().Be(content);
    }

    [Fact]
    public void Localization_Should_Replace_Providers_In_The_Configured_Order()
    {
        using var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DefaultCulture"] = "tr", ["SupportedCultures:0"] = "tr", ["SupportedCultures:1"] = "en"
        });
        var localization = new DrnLocalizationSettings();
        configuration.Bind(localization, options => options.BindNonPublicProperties = true);
        var appSettings = Substitute.For<IAppSettings>();
        appSettings.Localization.Returns(localization);
        appSettings.GetAppSpecificName("Culture").Returns("_regression_Culture");
        var options = new RequestLocalizationOptions();
        var oldProvider = new CustomRequestCultureProvider(_ => Task.FromResult<ProviderCultureResult?>(null));
        options.RequestCultureProviders.Add(oldProvider);

        new DefaultsProgram().ConfigureLocalization(options, appSettings);

        options.RequestCultureProviders.Select(provider => provider.GetType()).Should().Equal(
            typeof(CookieRequestCultureProvider), typeof(QueryStringRequestCultureProvider), typeof(AcceptLanguageHeaderRequestCultureProvider));
        options.RequestCultureProviders.Should().NotContain(oldProvider);
        ((CookieRequestCultureProvider)options.RequestCultureProviders[0]).CookieName.Should().Be("_regression_Culture");
        options.DefaultRequestCulture.Culture.Name.Should().Be("tr");
        options.DefaultRequestCulture.UICulture.Name.Should().Be("tr");
        options.SupportedCultures!.Select(culture => culture.Name).Should().Equal("tr", "en");
        options.SupportedUICultures!.Select(culture => culture.Name).Should().Equal("tr", "en");
    }

    private static ClaimsIdentity Account(string subject, bool authenticated = true) =>
        new([new Claim(ClaimTypes.NameIdentifier, subject)], authenticated ? "test" : null);

    [Fact]
    public void SecurityPolicies_Should_Configure_Each_Application_Policy_Once()
    {
        var program = new SecurityProgram();
        var services = new ServiceCollection();
        var builder = services.AddSecurityHeaderPolicies();
        using var provider = services.BuildServiceProvider();

        program.ConfigurePolicies(builder, provider, Substitute.For<IAppSettings>());

        program.ReportsConfigured.Should().Be(1);
    }

    [Theory]
    [DataInlineUnit(" ")]
    [DataInlineUnit(CspFor.CspPolicySelf)]
    [DataInlineUnit(CspFor.CspPolicyInline)]
    [DataInlineUnit(CspFor.CspPolicySwagger)]
    public void Custom_Csp_Should_Reject_Blank_And_Reserved_Names_During_Configuration(string name)
    {
        var policies = new DrnCspOptions();
        Action configure = () => policies.Add(name, csp => csp.AddFrameSrc().Self());
        configure.Should().Throw<ConfigurationException>().WithMessage("*ConfigureCspPolicies*");
    }

    [Theory]
    [DataInlineUnit]
    public async Task Scope_Csp_Should_Select_Only_For_The_Active_Request(DrnTestContextUnit services)
    {
        var accessor = Substitute.For<IHttpContextAccessor>();
        services.ServiceCollection.AddSingleton(accessor);
        ScopeContext.InitializeForTest(services);
        var first = new DefaultHttpContext();
        accessor.HttpContext.Returns(first);
        var csp = ScopeContext.Csp;
        await Task.Yield();
        csp.Use("Reports");
        first.Items[CspFor.CspPolicyName].Should().Be("Reports");

        var second = new DefaultHttpContext();
        accessor.HttpContext.Returns(second);
        ScopeContext.Csp.UseSelf();
        second.Items[CspFor.CspPolicyName].Should().Be(CspFor.CspPolicySelf);
        ScopeContext.Csp.UseInline();
        second.Items[CspFor.CspPolicyName].Should().Be(CspFor.CspPolicyInline);
        first.Items[CspFor.CspPolicyName].Should().Be("Reports");

        accessor.HttpContext.Returns((HttpContext?)null);
        Action select = () => ScopeContext.Csp.Use("Reports");
        select.Should().Throw<InvalidOperationException>().WithMessage("*ScopeContext.Csp*active DRN HTTP request*");
    }

    [Fact]
    public void Custom_Csp_Should_Reject_Duplicate_Names_And_Missing_Callbacks()
    {
        var policies = new DrnCspOptions();
        policies.Add("Reports", csp => csp.AddFrameSrc().Self());
        Action duplicate = () => policies.Add("Reports", csp => csp.AddFrameSrc().None());
        Action missing = () => policies.Add("Preview", null!);

        duplicate.Should().Throw<ConfigurationException>().WithMessage("*already defines 'Reports'*");
        missing.Should().Throw<ConfigurationException>().WithMessage("*callback for 'Preview'*");
    }

    [Fact]
    public void Csp_Selection_After_Response_Start_Should_Fail_And_Keep_The_Original_Selection()
    {
        var http = new DefaultHttpContext();
        var response = Substitute.For<IHttpResponseFeature>();
        http.Features.Set(response);
        CspFor.Use(http, "Reports");
        response.HasStarted.Returns(true);

        Action select = () => CspFor.UseInline(http);

        select.Should().Throw<InvalidOperationException>().WithMessage("*before the response starts*");
        http.Items[CspFor.CspPolicyName].Should().Be("Reports");
    }

    [Fact]
    public void Csp_Selection_Should_Require_An_Allowed_Name_And_A_Registered_Policy()
    {
        var http = new DefaultHttpContext();
        var inline = Substitute.For<IReadOnlyHeaderPolicyCollection>();
        var policies = new Dictionary<string, IReadOnlyHeaderPolicyCollection>(StringComparer.OrdinalIgnoreCase)
        {
            [CspFor.CspPolicyInline] = inline,
            ["host-only"] = inline
        };
        var reports = Substitute.For<IReadOnlyHeaderPolicyCollection>();
        var custom = new Dictionary<string, IReadOnlyHeaderPolicyCollection>(StringComparer.Ordinal) { ["Reports"] = reports };
        IReadOnlyHeaderPolicyCollection? Resolve(PathString? swaggerPrefix = null) =>
            DrnSecurityConfigurator.ResolveCsp(http, swaggerPrefix, policies, custom);

        foreach (var selection in new object?[] { null, 42, " ", "csppolicyinline", "host-only", "reports", CspFor.CspPolicySwagger })
        {
            http.Items[CspFor.CspPolicyName] = selection;
            Resolve().Should().BeNull();
        }

        CspFor.UseSelf(http);
        Resolve().Should().BeNull();
        CspFor.UseInline(http);
        Resolve().Should().BeSameAs(inline);
        CspFor.Use(http, "Reports");
        Resolve().Should().BeSameAs(reports);

        http.Request.Path = "/Docs/index.html";
        var prefix = new PathString("/docs");
        Resolve(prefix).Should().BeNull();
        policies.Add(CspFor.CspPolicySwagger, inline);
        Resolve(prefix).Should().BeSameAs(inline);
        DrnSecurityConfigurator.MarkReplacementHtml(http);
        CspFor.Use(http, "Reports");
        Resolve().Should().BeNull();
        Resolve(prefix).Should().BeSameAs(inline);
    }

    private static async Task RunValidateEndpointsAsync<TProgram>(bool registerIdentityQueue = false, params Endpoint[] endpoints)
        where TProgram : PageValidationBaseProgram<TProgram>, IDrnProgram, new()
    {
        using var appSettings = SettingsProvider.Development();
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        using var configuration = builder.Configuration;
        var program = new TProgram();
        builder.Services.AddLogging();
        builder.Services.AddRouting();
        var server = Substitute.For<IServer>();
        server.Features.Returns(new FeatureCollection());
        builder.Services.AddSingleton(server);
        var helper = Substitute.For<IEndpointHelper>();
        helper.EndpointDataSource.Returns(new DefaultEndpointDataSource(endpoints));
        builder.Services.AddSingleton(helper);
        builder.Services.AddSingleton<IEndpointAccessor>(new EndpointAccessor(helper, [], [], [], typeof(TProgram)));
        DrnPageConfigurator.Register<TProgram>(builder.Services, program.ApplyPages);
        if (registerIdentityQueue)
            IdentityEmailDelivery.RegisterResendQueue(builder.Services);
        await using var app = builder.Build();
        app.UseRouting();
        var accessor = app.Services.GetRequiredService<IEndpointAccessor>();
        accessor.PageEndpointByPaths.Should().BeEmpty();
        program.RunValidateEndpoints(app, appSettings);
        accessor.Endpoints.Should().Equal(endpoints);
        foreach (var route in endpoints.OfType<RouteEndpoint>())
        {
            var page = route.Metadata.GetRequiredMetadata<PageActionDescriptor>();
            accessor.PageEndpointByPaths[page.RelativePath].PrimaryEndpoint.Should().BeSameAs(route);
        }
    }

    private sealed class FailingStartupCheck : IDrnStartupCheck, IAsyncDisposable
    {
        internal bool Disposed { get; private set; }
        public Task ValidateAsync(CancellationToken cancellationToken = default) =>
            throw ExceptionFor.Configuration("Custom startup check failed.");

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    // These programs expose isolated options hooks; neither starts an application or serves as a test host.
    private sealed class DefaultsProgram : DrnProgramBase<DefaultsProgram>, IDrnProgram
    {
        public static NLogAspNetCoreOptions LoggingOptions => NLogOptions;
        private readonly IAppSettings _settings = Substitute.For<IAppSettings>();
        public bool RenewalEnabled { get; init; } = true;
        public int RenewalCalls { get; private set; }
        public AuthenticationClaimConfig? RenewalClaims { get; private set; }
        public static Task Main(string[] args) => Task.CompletedTask;
        public void RegisterIdentity(IServiceCollection services)
        {
            services.Configure<DrnIdentityOptions>(ConfigureIdentityOptions);
            services.AddDrnIdentityApiEndpoints<IdentityUser>();
        }
        public static void ConfigureRenewal(SecurityStampValidatorOptions options) =>
            DrnSecurityConfigurator.ConfigureSecurityStampValidatorOptions(options, AuthenticationClaimConfig.Default);
        public void ConfigureMvc(IMvcBuilder builder) => ConfigureMvcBuilder(builder, _settings);
        public void ConfigureLocalization(RequestLocalizationOptions options, IAppSettings settings) =>
            ConfigureRequestLocalizationOptions(settings)(options);
        protected override void ConfigureIdentityOptions(DrnIdentityOptions options)
        {
            options.Renewal.Enabled = RenewalEnabled;
            options.Renewal.ConfigureSecurityStampValidator = (validator, claims) =>
            {
                RenewalCalls++;
                RenewalClaims = claims;
                validator.ValidationInterval = TimeSpan.FromMinutes(7);
            };
        }
        protected override Task AddServicesAsync(WebApplicationBuilder builder, IAppSettings appSettings, IScopedLog scopedLog) =>
            Task.CompletedTask;
    }

    private abstract class PageValidationBaseProgram<TProgram> : DrnProgramBase<TProgram>
        where TProgram : PageValidationBaseProgram<TProgram>, IDrnProgram, new()
    {
        public void ApplyPages(DrnPageOptions options) => ConfigurePages(options);
        public void RunValidateEndpoints(WebApplication application, IAppSettings appSettings) => ValidateEndpoints(application, appSettings);
        protected override Task AddServicesAsync(WebApplicationBuilder builder, IAppSettings appSettings, IScopedLog scopedLog) => Task.CompletedTask;
    }

    private sealed class MissingErrorPageProgram : PageValidationBaseProgram<MissingErrorPageProgram>, IDrnProgram
    {
        public static Task Main(string[] args) => Task.CompletedTask;
        protected override void ConfigurePages(DrnPageOptions options) => options.ServerErrorPage = "/Missing/Error";
    }

    private sealed class MissingConfirmationPageProgram : PageValidationBaseProgram<MissingConfirmationPageProgram>, IDrnProgram
    {
        public static Task Main(string[] args) => Task.CompletedTask;
        protected override void ConfigurePages(DrnPageOptions options) => options.Confirmation.ResultPage = "/Missing/Confirm";
    }

    private sealed class IncompatiblePageModelProgram : PageValidationBaseProgram<IncompatiblePageModelProgram>, IDrnProgram
    {
        public static Task Main(string[] args) => Task.CompletedTask;
        protected override void ConfigurePages(DrnPageOptions options) => options.NotFoundPage = "/WrongModel";
    }

    private sealed class ValidPageModelProgram : PageValidationBaseProgram<ValidPageModelProgram>, IDrnProgram
    {
        public static Task Main(string[] args) => Task.CompletedTask;
        protected override void ConfigurePages(DrnPageOptions options) => options.NotFoundPage = "/GoodNotFound";
    }

    private sealed class SecurityProgram : DrnProgramBase<SecurityProgram>, IDrnProgram
    {
        public static NLogAspNetCoreOptions LoggingOptions => NLogOptions;
        public int ReportsConfigured { get; private set; }

        protected override void ConfigureCspPolicies(DrnCspOptions policies)
        {
            policies.Add("Reports", csp =>
            {
                ReportsConfigured++;
                csp.AddFrameSrc().Self();
            });
        }

        public static Task Main(string[] args) => Task.CompletedTask;

        public void ConfigurePolicies(SecurityHeaderPolicyBuilder builder, IServiceProvider provider, IAppSettings appSettings) =>
            ConfigureSecurityHeaderPolicyBuilder(builder, provider, appSettings);

        protected override Task AddServicesAsync(WebApplicationBuilder builder, IAppSettings appSettings, IScopedLog scopedLog) =>
            Task.CompletedTask;
    }

    private sealed class LoggingProbeState
    {
        public int ConfigureLoggingCalls { get; set; }
    }

    private sealed class LoggingProbeProgram : DrnProgramBase<LoggingProbeProgram>, IDrnProgram
    {
        public static readonly AsyncLocal<LoggingProbeState?> CurrentState = new();

        public static Task Main(string[] args) => Task.CompletedTask;

        protected override void ConfigureLoggingBuilder(IAppSettings appSettings, ILoggingBuilder loggingBuilder)
        {
            if (CurrentState.Value is { } state)
                state.ConfigureLoggingCalls++;

            loggingBuilder.ClearProviders();
        }

        protected override Task AddServicesAsync(WebApplicationBuilder builder, IAppSettings appSettings, IScopedLog scopedLog) =>
            Task.CompletedTask;
    }

    private sealed class DirectLoggingProbeProgram : DrnProgramBase<DirectLoggingProbeProgram>, IDrnProgram
    {
        internal IDisposable? OriginalContentRoot { get; private set; }
        internal IDisposable? OriginalWebRoot { get; private set; }

        public static Task Main(string[] args) => Task.CompletedTask;

        protected override void ConfigureApplicationBuilder(WebApplicationBuilder applicationBuilder, IAppSettings appSettings)
        {
            // Static web assets can wrap the web root before the external builder callback.
            OriginalContentRoot = applicationBuilder.Environment.ContentRootFileProvider as IDisposable;
            OriginalWebRoot = applicationBuilder.Environment.WebRootFileProvider as IDisposable;
            ConfigureLoggingBuilder(appSettings, applicationBuilder.Logging);
            ConfigureWebHostBuilder(appSettings, applicationBuilder.WebHost);
        }

        protected override Task AddServicesAsync(WebApplicationBuilder builder, IAppSettings appSettings, IScopedLog scopedLog) =>
            Task.CompletedTask;
    }
}
