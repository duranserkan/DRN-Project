using DRN.Framework.Hosting.Identity;
using DRN.Test.Utils.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Framework.Testing.Providers;

public class IdentityTicketTests
{
    [Theory]
    [DataInlineUnit("Development", "", "https", false)]
    [DataInlineUnit("Production", "", "https", true)]
    [DataInlineUnit("Production", "/gateway", "https", false)]
    [DataInlineUnit("Production", "", "http", false)]
    public void Cookie_Header_Should_Round_Trip_Through_The_Host_Manager(
        string environment, string pathBase, string scheme, bool prefixed)
    {
        var host = Substitute.For<IHostEnvironment>();
        host.EnvironmentName.Returns(environment);
        var services = new ServiceCollection().AddSingleton(host);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddDrnIdentity<IdentityUser>();
        if (scheme == "http")
            services.ConfigureApplicationCookie(cookie => cookie.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(IdentityConstants.ApplicationScheme)),
            IdentityConstants.ApplicationScheme);
        var http = new DefaultHttpContext { Request = { PathBase = pathBase, Scheme = scheme } };

        var header = IdentityTicket.CookieHeader(options, ticket, http.Request.PathBase, http.Request.Scheme);

        var name = options.Cookie.Name!;
        header.StartsWith(prefixed ? $"__Host-{name}=" : $"{name}=", StringComparison.Ordinal).Should().BeTrue();
        http.Request.Headers.Cookie = header;
        var value = options.CookieManager!.GetRequestCookie(http, name);
        Assert.NotNull(value);
        var restored = options.TicketDataFormat.Unprotect(value);
        Assert.NotNull(restored);
        restored.AuthenticationScheme.Should().Be(ticket.AuthenticationScheme);
    }

    [Fact]
    public void Cookie_Header_Should_Include_All_Chunks_Without_Response_Attributes()
    {
        const string name = "test.identity";
        var manager = new ChunkingCookieManager { ChunkSize = 512 };
        var options = new CookieAuthenticationOptions
        {
            Cookie = { Name = name }, CookieManager = manager, TicketDataFormat = CreateTicketFormat()
        };
        var payload = new string('x', 1024);
        var identity = new ClaimsIdentity([new Claim("payload", payload)], IdentityConstants.ApplicationScheme);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), IdentityConstants.ApplicationScheme);
        var http = new DefaultHttpContext();

        http.Request.Headers.Cookie = IdentityTicket.CookieHeader(options, ticket);

        http.Request.Cookies.Count.Should().BeGreaterThan(1);
        http.Request.Cookies.Keys.All(key => key.StartsWith(name, StringComparison.Ordinal)).Should().BeTrue();
        var value = manager.GetRequestCookie(http, name);
        Assert.NotNull(value);
        var restored = options.TicketDataFormat.Unprotect(value);
        Assert.NotNull(restored);
        (restored.Principal.FindFirst("payload")?.Value).Should().Be(payload);
    }

    [Fact]
    public void Server_Side_Sessions_Should_Fail_Before_Changing_The_Ticket()
    {
        var options = new CookieAuthenticationOptions
        {
            Cookie = { Name = "test.identity" }, TicketDataFormat = CreateTicketFormat(), SessionStore = Substitute.For<ITicketStore>()
        };
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(), IdentityConstants.ApplicationScheme);
        Action create = () => IdentityTicket.CookieHeader(options, ticket);
        create.Should().Throw<ConfigurationException>().WithMessage("*SessionStore*");
        ticket.Properties.Items.Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public void Cookie_Header_Should_Protect_The_Original_Session_Start_Across_Renewals(bool hasIssueTime)
    {
        var clock = new TestTimeProvider(DateTimeOffset.UnixEpoch.AddDays(1));
        var options = new CookieAuthenticationOptions
        {
            Cookie = { Name = "test.identity" },
            TimeProvider = clock,
            TicketDataFormat = CreateTicketFormat()
        };
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(IdentityConstants.ApplicationScheme)),
            IdentityConstants.ApplicationScheme);
        if (hasIssueTime) ticket.Properties.IssuedUtc = clock.UtcNow.AddMinutes(-5);
        var expected = ticket.Properties.IssuedUtc ?? clock.UtcNow;

        var original = IdentityTicket.CookieHeader(options, ticket);
        clock.Advance(TimeSpan.FromHours(1));
        ticket.Properties.IssuedUtc = clock.UtcNow;
        var renewed = IdentityTicket.CookieHeader(options, ticket);

        foreach (var header in new[] { original, renewed })
        {
            const string prefix = "test.identity=";
            header.StartsWith(prefix, StringComparison.Ordinal).Should().BeTrue();
            var restored = options.TicketDataFormat.Unprotect(header[prefix.Length..]);
            restored.Should().NotBeNull();
            restored!.AuthenticationScheme.Should().Be(ticket.AuthenticationScheme);
            // A missing start must not pass by falling back to the original issue time.
            restored.Properties.IssuedUtc = null;
            IdentityApplicationCookieEvents.RecordSessionStart(restored.Properties, clock).Should().Be(expected);
        }
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public void Incomplete_Cookie_Options_Should_Fail_Before_Changing_The_Ticket(bool missingName)
    {
        var options = new CookieAuthenticationOptions { Cookie = new CookieBuilder() };
        if (missingName) options.TicketDataFormat = CreateTicketFormat();
        else options.Cookie.Name = "test.identity";
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(), IdentityConstants.ApplicationScheme);
        Action create = () => IdentityTicket.CookieHeader(options, ticket);
        create.Should().Throw<ConfigurationException>();
        ticket.Properties.Items.Should().BeEmpty();
    }

    private static TicketDataFormat CreateTicketFormat() =>
        new(new EphemeralDataProtectionProvider().CreateProtector("identity-ticket"));
}
