using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Extensions;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Http.Features;
using SetCookieHeaderValue = Microsoft.Net.Http.Headers.SetCookieHeaderValue;
using HeaderSameSite = Microsoft.Net.Http.Headers.SameSiteMode;

namespace DRN.Test.Unit.Tests.Framework.Hosting;

public class AppCookieTests
{
    [Fact]
    public void Registered_Cookies_Should_Be_Configured_Once_And_Stay_Local_To_Their_Host()
    {
        using var settings = SettingsProvider.Development();
        var calls = 0;
        var first = new AppCookieRegistry(settings, cookies => cookies.Add("Theme", options =>
        {
            calls++;
            options.IsEssential = true;
            options.Path = "/first";
        }));
        var second = new AppCookieRegistry(settings, cookies => cookies.Add("Theme", options => options.Path = "/second"));
        calls.Should().Be(1);

        var http = new DefaultHttpContext();
        http.Request.Headers.Cookie = $"{settings.GetCookieName("Theme")}=light";
        var cookies = new ScopeCookies(http, first);
        cookies.Get("Theme").Should().Be("light");
        cookies.Append("Theme", "dark");
        cookies.Get("Theme").Should().Be("light");
        ResponseCookie(http).Path.Value.Should().Be("/first");
        http.Response.Headers.Remove("Set-Cookie");
        cookies.Delete("Theme");
        cookies.Get("Theme").Should().Be("light");
        ResponseCookie(http).Path.Value.Should().Be("/first");
        calls.Should().Be(1);

        var other = new DefaultHttpContext();
        var otherCookies = new ScopeCookies(other, second);
        otherCookies.Append("Theme", "dark");
        other.Response.Headers.SetCookie.Should().BeEmpty();
        otherCookies.Delete("Theme");
        ResponseCookie(other).Path.Value.Should().Be("/second");
    }

    [Theory]
    [DataInlineUnit("Theme")]
    [DataInlineUnit("theme")]
    public void Registered_Purposes_Should_Be_Unique_Ignoring_Case(string duplicate)
    {
        using var settings = SettingsProvider.Development();
        var register = () => new AppCookieRegistry(settings, definitions =>
        {
            definitions.Add("Theme", options => options.IsEssential = true);
            definitions.Add(duplicate, options => options.Path = "/ui");
        });

        register.Should().Throw<ConfigurationException>().WithMessage("*ConfigureCookies*Theme*unique ignoring case*");
    }

    [Fact]
    public void Incorrect_Casing_Should_Not_Read_An_Alias_Or_Modify_Pending_Cookies()
    {
        using var settings = SettingsProvider.Development();
        var registry = new AppCookieRegistry(settings, definitions => definitions.Add("Theme", options =>
        {
            options.IsEssential = true;
            options.Path = "/ui";
        }));
        var http = new DefaultHttpContext();
        http.Request.Headers.Cookie = $"{settings.GetCookieName("Theme")}=light";
        var cookies = new ScopeCookies(http, registry);
        cookies.Get("Theme").Should().Be("light");
        cookies.Append("Theme", "dark");
        var pending = http.Response.Headers.SetCookie.Single();

        Action read = () => cookies.Get("theme");
        Action append = () => cookies.Append("theme", "light");
        Action delete = () => cookies.Delete("theme");
        read.Should().Throw<ConfigurationException>().WithMessage("*exact registered cookie purpose 'Theme'*");
        append.Should().Throw<ConfigurationException>().WithMessage("*exact registered cookie purpose 'Theme'*");
        delete.Should().Throw<ConfigurationException>().WithMessage("*exact registered cookie purpose 'Theme'*");
        http.Response.Headers.SetCookie.Single().Should().Be(pending);
    }

    [Theory]
    [DataInlineUnit("Identity")]
    [DataInlineUnit("challenge")]
    [DataInlineUnit("REMEMBERCLIENT")]
    [DataInlineUnit("Antiforgery")]
    [DataInlineUnit("CookieConsent")]
    [DataInlineUnit("cULture")]
    public void Framework_Purposes_Should_Be_Reserved_For_All_Application_Cookie_Paths(string purpose)
    {
        using var settings = SettingsProvider.Development();
        settings.GetCookieName(purpose).Should().NotBeNullOrEmpty();
        var create = () => new AppCookie(settings, purpose);
        var register = () => new AppCookieRegistry(settings, definitions => definitions.Add(purpose));
        var http = new DefaultHttpContext();
        var cookies = new ScopeCookies(http, new AppCookieRegistry(settings, definitions => definitions.Add("Theme")));
        Action read = () => cookies.Get(purpose);
        Action append = () => cookies.Append(purpose, "value");
        Action delete = () => cookies.Delete(purpose);

        create.Should().Throw<ConfigurationException>().WithMessage("*reserved by DRN*");
        register.Should().Throw<ConfigurationException>().WithMessage("*reserved by DRN*");
        read.Should().Throw<ConfigurationException>().WithMessage("*reserved by DRN*");
        append.Should().Throw<ConfigurationException>().WithMessage("*reserved by DRN*");
        delete.Should().Throw<ConfigurationException>().WithMessage("*reserved by DRN*");
        http.Response.Headers.SetCookie.Should().BeEmpty();
    }

    [Fact]
    public void Unregistered_Purposes_Should_Keep_Defaults_Without_Growing_The_Registry()
    {
        using var settings = SettingsProvider.Development();
        var registry = new AppCookieRegistry(settings, definitions => definitions.Add("Theme"));
        var http = new DefaultHttpContext();
        var cookies = new ScopeCookies(http, registry);
        cookies.CanTrack.Should().BeFalse();
        cookies.Append("Theme", "light");
        cookies.Append("Dynamic.1", "value");
        http.Response.Headers.SetCookie.Should().BeEmpty();

        var consent = Substitute.For<ITrackingConsentFeature>();
        consent.CanTrack.Returns(true);
        http.Features.Set(consent);
        cookies.CanTrack.Should().BeTrue();
        foreach (var purpose in new[] { "Theme", "Dynamic.2" })
        {
            cookies.Append(purpose, "value");
            AssertSessionDefaults(http, settings.GetCookieName(purpose));
            http.Response.Headers.Remove("Set-Cookie");
        }
        registry.Find("Dynamic.2").Should().BeNull();
    }

    [Theory]
    [DataInlineUnit]
    public async Task Scope_Cookies_Without_A_Registry_Should_Keep_Defaults_Across_Await(DrnTestContextUnit services)
    {
        var http = new DefaultHttpContext();
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(http);
        services.ServiceCollection.AddSingleton(accessor);
        ScopeContext.InitializeForTest(services);
        var consent = Substitute.For<ITrackingConsentFeature>();
        services.GetService<AppCookieRegistry>().Should().BeNull();
        http.Features.Set(consent);
        var name = ScopeContext.Settings.GetCookieName("Theme");
        http.Request.Headers.Cookie = $"{name}=light";

        var cookies = ScopeContext.Cookies;
        cookies.Get("Theme").Should().Be("light");
        cookies.CanTrack.Should().BeFalse();
        cookies.Append("Theme", "dark");
        http.Response.Headers.SetCookie.Should().BeEmpty();
        await Task.Yield();
        consent.CanTrack.Returns(true);
        cookies.CanTrack.Should().BeTrue();
        cookies.Append("Theme", "dark");

        var issued = AssertSessionDefaults(http, name);
        issued.Value.Value.Should().Be("dark");
    }

    [Theory]
    [DataInlineUnit]
    public void Scope_Cookies_Should_Follow_The_Active_Request(DrnTestContextUnit services)
    {
        var accessor = Substitute.For<IHttpContextAccessor>();
        services.ServiceCollection.AddSingleton(accessor);
        ScopeContext.InitializeForTest(services);
        var name = ScopeContext.Settings.GetCookieName("Theme");
        var first = new DefaultHttpContext();
        first.Request.Headers.Cookie = $"{name}=dark";
        accessor.HttpContext.Returns(first);

        ScopeContext.Cookies.Get("Theme").Should().Be("dark");

        var second = new DefaultHttpContext();
        accessor.HttpContext.Returns(second);
        ScopeContext.Cookies.Get("Theme").Should().BeNull();
        ScopeContext.Cookies.Delete("Theme");
        ResponseCookie(second).Path.Value.Should().Be("/");
        first.Response.Headers.SetCookie.Should().BeEmpty();

        accessor.HttpContext.Returns((HttpContext?)null);
        Action read = () => ScopeContext.Cookies.Get("Theme");
        read.Should().Throw<InvalidOperationException>().WithMessage("*active DRN HTTP request*");
    }

    [Theory]
    [DataInlineUnit(true, "http", false)]
    [DataInlineUnit(true, "https", true)]
    [DataInlineUnit(false, "http", true)]
    [DataInlineUnit(false, "https", true)]
    public void Defaults_Should_Require_Consent_And_Use_Secure_Transport(bool development, string scheme, bool secure)
    {
        var settings = Substitute.For<IAppSettings>();
        settings.IsDevelopmentEnvironment.Returns(development);
        settings.GetAppSpecificName("Preferences").Returns("_app.Preferences");
        var cookie = new AppCookie(settings, "Preferences");
        var http = new DefaultHttpContext { Request = { Scheme = scheme } };
        cookie.Get(http).Should().BeNull();
        cookie.Append(http, "dark");
        http.Response.Headers.SetCookie.Should().BeEmpty();

        var consent = Substitute.For<ITrackingConsentFeature>();
        http.Features.Set(consent);
        consent.CanTrack.Returns(true);
        cookie.Append(http, "dark");

        var issued = AssertSessionDefaults(http, "_app.Preferences");
        issued.Secure.Should().Be(secure);

        consent.CanTrack.Returns(false);
        http.Response.Headers.Remove("Set-Cookie");
        cookie.Delete(http);
        var deleted = ResponseCookie(http);
        deleted.Name.Value.Should().Be(issued.Name.Value);
        deleted.Secure.Should().Be(secure);
        deleted.Expires.Should().Be(DateTimeOffset.UnixEpoch);
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("")]
    [DataInlineUnit("relative")]
    public void Cookie_Path_Should_Not_Depend_On_The_Request_Directory(string? path)
    {
        using var settings = SettingsProvider.Development();
        var create = () => new AppCookie(settings, "Preferences", options => options.Path = path);
        create.Should().Throw<ConfigurationException>().WithMessage("*cookie path*");
    }

    [Theory]
    [DataInlineUnit(SameSiteMode.Lax, true, HeaderSameSite.Lax)]
    [DataInlineUnit(SameSiteMode.None, false, HeaderSameSite.None)]
    public void Essential_Cookie_Should_Round_Trip_And_Delete_In_The_Original_Scope(
        SameSiteMode sameSite, bool secure, HeaderSameSite expectedSameSite)
    {
        using var settings = SettingsProvider.Development();
        CookieOptions? configured = null;
        var cookie = new AppCookie(settings, "Ui.Theme", options =>
        {
            configured = options;
            options.IsEssential = true;
            options.HttpOnly = false;
            options.Secure = secure;
            options.SameSite = sameSite;
            options.Domain = "example.test";
            options.Path = "/ui";
            options.MaxAge = TimeSpan.FromDays(1);
        });
        const string value = "light + dark / café";
        var local = new DefaultHttpContext { Request = { Scheme = "http" } };
        cookie.Append(local, value);
        ResponseCookie(local).Secure.Should().BeTrue();

        var first = new DefaultHttpContext { Request = { Scheme = "https", Host = new HostString("example.test"), Path = "/ui" } };
        cookie.Append(first, value);
        var issued = ResponseCookie(first);
        issued.Name.Value.Should().Be(settings.GetCookieName("Ui.Theme"));
        issued.HttpOnly.Should().BeFalse();
        issued.Secure.Should().BeTrue();
        issued.SameSite.Should().Be(expectedSameSite);
        issued.Domain.Value.Should().Be("example.test");
        issued.Path.Value.Should().Be("/ui");
        issued.MaxAge.Should().Be(TimeSpan.FromDays(1));

        configured!.Path = "/changed";
        var next = new DefaultHttpContext { Request = { Scheme = "https", Host = first.Request.Host, Path = "/ui/page" } };
        next.Request.Headers.Cookie = $"{issued.Name}={issued.Value}";
        cookie.Get(next).Should().Be(value);
        cookie.Delete(next);
        var deleted = ResponseCookie(next);
        deleted.Name.Value.Should().Be(issued.Name.Value);
        deleted.Path.Value.Should().Be(issued.Path.Value);
        deleted.Domain.Value.Should().Be(issued.Domain.Value);
        deleted.MaxAge.Should().BeNull();
        deleted.Expires.Should().Be(DateTimeOffset.UnixEpoch);
    }

    private static SetCookieHeaderValue ResponseCookie(HttpContext context) =>
        SetCookieHeaderValue.Parse(context.Response.Headers.SetCookie.Single()!);

    private static SetCookieHeaderValue AssertSessionDefaults(HttpContext context, string name)
    {
        var cookie = ResponseCookie(context);
        cookie.Name.Value.Should().Be(name);
        cookie.HttpOnly.Should().BeTrue();
        cookie.SameSite.Should().Be(HeaderSameSite.Strict);
        cookie.Path.Value.Should().Be("/");
        cookie.Domain.HasValue.Should().BeFalse();
        cookie.Expires.Should().BeNull();
        cookie.MaxAge.Should().BeNull();
        return cookie;
    }
}
