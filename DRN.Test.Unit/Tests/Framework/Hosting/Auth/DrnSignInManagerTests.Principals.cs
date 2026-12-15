using System.Diagnostics;
using System.Text.Json;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute.Extensions;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted.Identity;
using Sample.Hosted.Settings;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Auth;

public partial class DrnSignInManagerTests
{
    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Identity_Factory_Should_Issue_Configured_Claims_And_Native_Metadata(bool custom)
    {
        var config = custom
            ? new AuthenticationClaimConfig { Subject = new("uid"), Name = new("display"), Email = new("mail"), Roles = new("app-role") }
            : AuthenticationClaimConfig.Default;
        var store = Substitute.For<IUserRoleStore<IdentityUser>, IUserEmailStore<IdentityUser>>();
        store.GetUserIdAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>()).Returns("user");
        store.GetUserNameAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>()).Returns("User");
        store.GetRolesAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IList<string>>(["Admin"]));
        ((IUserEmailStore<IdentityUser>)store).GetEmailAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>())
            .Returns("user@example.test");
        var services = new ServiceCollection().AddLogging();
        if (custom) services.AddSingleton(config);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddSingleton<IUserStore<IdentityUser>>(store);
        services.AddSingleton(Substitute.For<IRoleStore<IdentityRole>>());
        services.AddIdentityCore<IdentityUser>().AddRoles<IdentityRole>();
        services.AddDrnIdentityApiEndpoints<IdentityUser>(options =>
        {
            options.ClaimsIdentity.UserIdClaimType = config.Subject.Type;
            options.ClaimsIdentity.UserNameClaimType = config.Name.Type;
            options.ClaimsIdentity.EmailClaimType = config.Email.Type;
            options.ClaimsIdentity.RoleClaimType = config.Roles.Type;
        });
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthenticationClaimConfig>().Should().BeSameAs(config);
        var manager = scope.ServiceProvider.GetRequiredService<SignInManager<IdentityUser>>();
        manager.Should().BeOfType<DrnSignInManager<IdentityUser>>();

        var principal = await manager.CreateUserPrincipalAsync(new IdentityUser());

        var identity = principal.Identity.Should().BeOfType<ClaimsIdentity>().Which;
        identity.NameClaimType.Should().Be(config.Name.Type);
        identity.RoleClaimType.Should().Be(config.Roles.Type);
        identity.Name.Should().Be("User");
        principal.IsInRole("Admin").Should().BeTrue();
        principal.HasClaim(config.Subject.Type, "user").Should().BeTrue();
        principal.HasClaim(config.Email.Type, "user@example.test").Should().BeTrue();
        var scoped = new ScopedUser(config);
        scoped.SetUser(principal);
        scoped.Id.Should().Be("user");
        scoped.Name.Should().Be(identity.Name);
        scoped.Email.Should().Be("user@example.test");
        scoped.IsInRole("Admin").Should().BeTrue();
        principal.Claims.Select(claim => claim.Type).Should().BeEquivalentTo(
            config.Subject.Type, config.Name.Type, config.Email.Type, config.Roles.Type);
    }

    [Theory]
    [DataInlineUnit(false, "missing")]
    [DataInlineUnit(false, "alias-only")]
    [DataInlineUnit(true, "wrong-user")]
    [DataInlineUnit(true, "missing")]
    [DataInlineUnit(true, "empty")]
    [DataInlineUnit(true, "conflicting-subject")]
    [DataInlineUnit(true, "conflicting-issuer")]
    [DataInlineUnit(true, "case-collision")]
    [DataInlineUnit(true, "anonymous")]
    public async Task Factory_Should_Require_Unambiguous_Authenticated_Account(bool custom, string scenario)
    {
        var config = custom ? new AuthenticationClaimConfig { Subject = new("uid") } : AuthenticationClaimConfig.Default;
        using var fixture = new SignInFixture(config);
        if (scenario is "missing" or "empty" or "alias-only" or "wrong-user")
        {
            fixture.FactoryIdentity.RemoveClaim(fixture.FactoryIdentity.FindFirst(config.Subject.Type)!);
            if (scenario == "empty") fixture.FactoryIdentity.AddClaim(new Claim(config.Subject.Type, ""));
            if (scenario == "alias-only") fixture.FactoryIdentity.AddClaim(new Claim("sub", fixture.User.Id));
            if (scenario == "wrong-user") fixture.FactoryIdentity.AddClaim(new Claim(config.Subject.Type, "other"));
        }
        if (scenario == "conflicting-subject") fixture.FactoryIdentity.AddClaim(new Claim(config.Subject.Type, "other"));
        if (scenario == "conflicting-issuer")
            fixture.FactoryIdentity.AddClaim(new Claim(config.Subject.Type, "user", ClaimValueTypes.String, "other-issuer"));
        if (scenario == "case-collision") fixture.FactoryIdentity.AddClaim(new Claim("UID", "other"));
        if (scenario == "anonymous") fixture.FactoryIdentity = new ClaimsIdentity(fixture.FactoryIdentity.Claims);

        var create = () => fixture.Manager.CreateUserPrincipalAsync(fixture.User);

        await create.Should().ThrowAsync<System.Security.SecurityException>();
    }

    [Fact]
    public async Task Factory_Claims_And_Metadata_Should_Be_Preserved_Without_Alias_Projection()
    {
        var config = new AuthenticationClaimConfig { Subject = new("uid"), Name = new("display", "username"), Roles = new("app-role", "group") };
        using var fixture = new SignInFixture(config);
        var source = fixture.FactoryIdentity;
        source.Label = "factory";
        source.BootstrapContext = "original-context";
        source.AddClaim(new Claim("username", "User", ClaimValueTypes.String, "issuer", "original"));
        source.FindFirst("username")!.Properties.Add("source", "factory");
        source.AddClaim(new Claim("group", "reader"));

        var principal = await fixture.Manager.CreateUserPrincipalAsync(fixture.User);

        var identity = principal.Identity.Should().BeOfType<ClaimsIdentity>().Which;
        identity.Should().NotBeSameAs(source);
        identity.NameClaimType.Should().Be(source.NameClaimType);
        identity.RoleClaimType.Should().Be(source.RoleClaimType);
        identity.Label.Should().Be(source.Label);
        identity.BootstrapContext.Should().BeSameAs(source.BootstrapContext);
        identity.Claims.Select(claim => claim.Type).Should().Equal(source.Claims.Select(claim => claim.Type));
        var alias = identity.FindFirst("username")!;
        alias.ValueType.Should().Be(ClaimValueTypes.String);
        alias.Issuer.Should().Be("issuer");
        alias.OriginalIssuer.Should().Be("original");
        alias.Properties["source"].Should().Be("factory");
        identity.HasClaim(config.Roles.Type, "reader").Should().BeFalse();
    }

    [Fact]
    public async Task CreateUserPrincipalAsync_Should_Strip_Stored_Ceremony_Claims_Including_AuthTime_And_Amr()
    {
        var config = new AuthenticationClaimConfig { Subject = new("uid"), Mfa = new("completed", "yes") };
        using var fixture = new SignInFixture(config);
        fixture.FactoryIdentity.AddClaim(new Claim(AuthClaimTypes.AuthenticationTime, "1700000000"));
        fixture.FactoryIdentity.AddClaim(new Claim(AuthClaimTypes.AuthenticationMethods, "hwk"));
        fixture.FactoryIdentity.AddClaim(new Claim(AuthClaimTypes.AuthenticationMethods, MfaClaimValues.Amr));
        fixture.FactoryIdentity.AddClaim(new Claim(ClaimTypes.AuthenticationMethod, "pwd"));
        fixture.FactoryIdentity.AddClaim(new Claim("completed", "yes"));
        fixture.FactoryIdentity.AddClaim(new Claim("department", "engineering"));

        var principal = await fixture.Manager.CreateUserPrincipalAsync(fixture.User);

        principal.FindAll(AuthClaimTypes.AuthenticationTime).Should().BeEmpty();
        principal.FindAll(AuthClaimTypes.AuthenticationMethods).Should().BeEmpty();
        principal.FindAll(ClaimTypes.AuthenticationMethod).Should().BeEmpty();
        principal.FindAll("completed").Should().BeEmpty();
        principal.HasClaim("department", "engineering").Should().BeTrue();
    }

    [Theory]
    [DataInlineUnit("amr", "mfa", true)]
    [DataInlineUnit("completed", "yes", true)]
    [DataInlineUnit("completed", "yes", false)]
    public async Task Direct_SignIn_Should_Map_Additional_Claims_Without_Invoking_Verification_Hook(
        string type, string value, bool suppliesMfaClaim)
    {
        var config = new AuthenticationClaimConfig { Subject = new("uid"), Mfa = new(type, value) };
        using var fixture = new SignInFixture(config);
        fixture.FactoryIdentity.AddClaim(new Claim(type, value));
        fixture.FactoryIdentity.AddClaim(new Claim("amr", "mfa"));
        var previous = new ClaimsPrincipal(new ClaimsIdentity([new Claim("uid", "previous")], "previous"));
        fixture.Http.User = previous;
        fixture.ScopedUser.SetUser(previous);
        fixture.ScopedUser.SetExemption("previous", previous);

        await fixture.Manager.SignInWithClaimsAsync(fixture.User, false,
            suppliesMfaClaim ? [new Claim("amr", "mfa")] : [new Claim("amr", "pwd")]);

        MfaPrincipal.IsCompleted(fixture.Http.User, config).Should().Be(suppliesMfaClaim);
        fixture.ScopedUser.Principal.Should().BeSameAs(fixture.Http.User);
        fixture.ScopedUser.Id.Should().Be(fixture.User.Id);
        fixture.ScopedUser.HasExemptionScheme.Should().BeFalse();
        MfaPrincipal.IsCompleted(fixture.ScopedUser, config, out _).Should().Be(suppliesMfaClaim);
        fixture.Manager.VerifiedSignIns.Should().Be(0);
        fixture.Http.User.HasClaim(type, value).Should().Be(suppliesMfaClaim);
        fixture.FactoryIdentity.HasClaim(type, value).Should().BeTrue();
    }

    [Fact]
    public async Task SignOutAsync_Should_Reset_HttpContext_User_And_ScopedUser_To_Anonymous()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>();
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        var authenticated = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, fixture.User.Id),
            new Claim(ClaimTypes.Name, fixture.User.UserName!)
        ], IdentityConstants.ApplicationScheme));
        fixture.Http.User = authenticated;
        fixture.ScopedUser.SetUser(authenticated);
        fixture.ScopedUser.Authenticated.Should().BeTrue();
        fixture.ScopedUser.Id.Should().Be(fixture.User.Id);

        await fixture.Manager.SignOutAsync();

        await fixture.Authentication.Received(1).SignOutAsync(fixture.Http, IdentityConstants.ApplicationScheme, Arg.Any<AuthenticationProperties?>());
        fixture.Http.User.Identity.Should().NotBeNull();
        fixture.Http.User.Identity!.IsAuthenticated.Should().BeFalse();
        fixture.ScopedUser.Authenticated.Should().BeFalse();
        fixture.ScopedUser.Id.Should().BeNull();
        fixture.ScopedUser.Principal.Should().BeSameAs(fixture.Http.User);
        log.EventId.Should().Be(HostingLogEvents.IdentityRevocation.Id);
        log.EventOutcome.Should().Be("completed");
        log.EventReason.Should().Be("sign_out");
        log.GetLogs()["IdentityAuditUserId"].Should().Be(fixture.User.Id);
        logger.ByEvent(HostingLogEvents.IdentityRevocation).Should().ContainSingle();
    }

    [Fact]
    public async Task Forced_SignOut_With_Standard_Identity_Should_Use_The_Current_Principal_When_Passed_Null()
    {
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default);
        var logger = new RecordingLogger<SignInManager<IdentityUser>>();
        var schemes = Substitute.For<IAuthenticationSchemeProvider>();
        schemes.GetSchemeAsync(Arg.Any<string>()).Returns((AuthenticationScheme?)null);
        var manager = new SignInManager<IdentityUser>(fixture.Manager.UserManager,
            fixture.Http.RequestServices.GetRequiredService<IHttpContextAccessor>(), fixture.Manager.ClaimsFactory,
            Options.Create(fixture.Manager.Options), logger, schemes, fixture.Confirmation);
        fixture.Http.User = new ClaimsPrincipal(fixture.FactoryIdentity);
        fixture.ScopedUser.SetUser(fixture.Http.User);

        await manager.SignOutForRevocationAsync(principal: null, reason: "expired_two_factor_sign_out");

        fixture.Http.User.Identity!.IsAuthenticated.Should().BeFalse();
        fixture.ScopedUser.Authenticated.Should().BeFalse();
        var entry = logger.ByEvent(HostingLogEvents.IdentityRevocation).Should().ContainSingle().Which;
        entry.Property("UserId").Should().Be(fixture.User.Id);
        entry.Property("EventReason").Should().Be("expired_two_factor_sign_out");
    }

    [Fact]
    public async Task Forced_Browser_Revocation_With_User_Should_Clear_Principal_And_Audit_Once()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>();
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger);
        fixture.Http.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, fixture.User.Id)], IdentityConstants.ApplicationScheme));
        fixture.ScopedUser.SetUser(fixture.Http.User);

        await IdentityMfaPolicy.SignOutBrowserAsync(fixture.Http, fixture.Manager, fixture.User, "setup_session_sign_out");

        await fixture.Authentication.Received(1).SignOutAsync(fixture.Http, IdentityConstants.ApplicationScheme, Arg.Any<AuthenticationProperties?>());
        fixture.Http.User.Identity!.IsAuthenticated.Should().BeFalse();
        fixture.ScopedUser.Authenticated.Should().BeFalse();
        var entry = logger.ByEvent(HostingLogEvents.IdentityRevocation).Should().ContainSingle().Which;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Property("EventOutcome").Should().Be("forced");
        entry.Property("EventReason").Should().Be("setup_session_sign_out");
    }

    [Fact]
    public async Task Forced_Browser_Revocation_Should_Leave_The_Audit_To_The_Caller()
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>();
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger);
        fixture.Http.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, fixture.User.Id)], IdentityConstants.ApplicationScheme));
        fixture.ScopedUser.SetUser(fixture.Http.User);

        await IdentityMfaPolicy.SignOutBrowserAsync(fixture.Http, fixture.Manager);

        await fixture.Authentication.Received(1).SignOutAsync(fixture.Http, IdentityConstants.ApplicationScheme, Arg.Any<AuthenticationProperties?>());
        fixture.Http.User.Identity!.IsAuthenticated.Should().BeFalse();
        fixture.ScopedUser.Authenticated.Should().BeFalse();
        logger.ByEvent(HostingLogEvents.IdentityRevocation).Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(true, "phone_number_changed", LogLevel.Information)]
    [DataInlineUnit(false, "expired_two_factor_sign_out", LogLevel.Warning)]
    public async Task Forced_SignOut_Overloads_Should_Invoke_Host_Override_Clear_Principal_And_Audit_Once(
        bool useUserOverload, string expectedReason, LogLevel expectedLevel)
    {
        var logger = new RecordingLogger<DrnSignInManager<IdentityUser>>();
        using var fixture = new SignInFixture(AuthenticationClaimConfig.Default, logger);
        using var settings = SettingsProvider.Development();
        var log = new ScopedLog(settings);
        fixture.Http.Features.Set<IScopedLog>(log);
        var authenticated = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, fixture.User.Id),
            new Claim(ClaimTypes.Name, fixture.User.UserName!)
        ], IdentityConstants.ApplicationScheme));
        fixture.Http.User = authenticated;
        fixture.ScopedUser.SetUser(authenticated);

        if (useUserOverload)
            await ((SignInManager<IdentityUser>)fixture.Manager).SignOutForRevocationAsync(fixture.User, expectedReason, expectedLevel, fixture.Http);
        else
            await ((SignInManager<IdentityUser>)fixture.Manager).SignOutForRevocationAsync(authenticated, expectedReason, expectedLevel, fixture.Http);

        fixture.Manager.ForcedSignOuts.Should().Be(1);
        await fixture.Authentication.Received(1).SignOutAsync(fixture.Http, IdentityConstants.ApplicationScheme, Arg.Any<AuthenticationProperties?>());
        fixture.Http.User.Identity!.IsAuthenticated.Should().BeFalse();
        fixture.ScopedUser.Authenticated.Should().BeFalse();
        log.EventId.Should().Be(HostingLogEvents.IdentityRevocation.Id);
        log.EventOutcome.Should().Be("forced");
        log.EventReason.Should().Be(expectedReason);
        var logs = log.GetLogs();
        logs["IdentityAuditUserId"].Should().Be(fixture.User.Id);
        logs.Should().NotContainKey("AdditionalEvents");
        var entry = logger.ByEvent(HostingLogEvents.IdentityRevocation).Should().ContainSingle().Which;
        entry.Level.Should().Be(expectedLevel);
        entry.Property("EventOutcome").Should().Be("forced");
        entry.Property("EventReason").Should().Be(expectedReason);
        fixture.Http.User = authenticated;
        await fixture.Manager.SignOutAsync();
        fixture.Manager.ForcedSignOuts.Should().Be(1);
        logger.ByEvent(HostingLogEvents.IdentityRevocation).Last().Property("EventReason").Should().Be("sign_out");
    }

    [Theory]
    [DataInlineUnit("matching", true)]
    [DataInlineUnit("different-marker", true)]
    [DataInlineUnit("other-account", false)]
    [DataInlineUnit("conflicting-subject", false)]
    [DataInlineUnit("other-issuer", false)]
    public async Task Explicit_Refresh_Should_Preserve_Original_Evidence_Only_For_The_Same_Account(string scenario, bool allowed)
    {
        var config = new AuthenticationClaimConfig { Subject = new("uid"), Mfa = new("completed", "yes") };
        using var fixture = new SignInFixture(config);
        var source = new ClaimsIdentity([
            new Claim("uid", scenario == "other-account" ? "other" : "user", ClaimValueTypes.String,
                scenario == "other-issuer" ? "other-issuer" : ClaimsIdentity.DefaultIssuer),
            new Claim("amr", "pwd"), new Claim("amr", "otp"), new Claim("completed", "yes"),
            new Claim("auth_time", "1700000000", ClaimValueTypes.Integer64)
        ], IdentityConstants.ApplicationScheme);
        source.FindFirst("completed")!.Properties.Add("evidence", "original");
        if (scenario == "different-marker")
        {
            source.RemoveClaim(source.FindFirst("completed")!);
            source.AddClaim(new Claim("amr", "mfa"));
        }
        if (scenario == "conflicting-subject") source.AddClaim(new Claim(config.Subject.Type, "other"));
        var properties = new AuthenticationProperties { IsPersistent = true };
        fixture.Authentication.AuthenticateAsync(fixture.Http, IdentityConstants.ApplicationScheme)
            .Returns(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(source), properties, IdentityConstants.ApplicationScheme)));
        fixture.FactoryIdentity.AddClaim(new Claim("auth_time", "1800000000"));
        fixture.FactoryIdentity.AddClaim(new Claim("completed", "yes"));

        var refresh = () => fixture.Manager.RefreshSignInAsync(fixture.User);
        if (scenario == "other-issuer")
            await refresh.Should().ThrowAsync<System.Security.SecurityException>();
        else
            await refresh();

        fixture.Manager.VerifiedSignIns.Should().Be(0);
        if (!allowed)
        {
            await fixture.Authentication.DidNotReceive().SignInAsync(Arg.Any<HttpContext>(), Arg.Any<string>(),
                Arg.Any<ClaimsPrincipal>(), Arg.Any<AuthenticationProperties>());
            return;
        }
        await fixture.Authentication.Received(1).SignInAsync(fixture.Http, IdentityConstants.ApplicationScheme,
            Arg.Any<ClaimsPrincipal>(), properties);
        var renewed = fixture.Http.User;
        string[] expectedMethods = scenario == "different-marker" ? ["pwd", "otp", "mfa"] : ["pwd", "otp"];
        renewed.FindAll("amr").Select(claim => claim.Value).Should().Equal(expectedMethods);
        if (scenario == "different-marker")
            renewed.FindFirst("completed").Should().BeNull();
        else
            renewed.FindFirst("completed")!.Properties["evidence"].Should().Be("original");
        renewed.FindFirst("auth_time")!.Value.Should().Be("1700000000");
        MfaPrincipal.IsCompleted(renewed, config).Should().Be(scenario != "different-marker");
        fixture.ScopedUser.Principal.Should().BeSameAs(fixture.Http.User);
        MfaPrincipal.IsCompleted(fixture.ScopedUser, config, out _).Should().Be(scenario != "different-marker");
        source.FindFirst("auth_time")!.Value.Should().Be("1700000000");
    }

    [Theory]
    [DataInlineUnit(false, false, null)]
    [DataInlineUnit(true, false, null)]
    [DataInlineUnit(true, true, "urn:mfa")]
    public async Task SignInWithClaimsAsync_Should_Not_Issue_Unearned_MultiValue_Or_Untrusted_Mfa_Claims(
        bool hasIssuedValue, bool trustLocalIssuer, string? expectedAcr)
    {
        var mfaConfig = (hasIssuedValue, trustLocalIssuer) switch
        {
            (false, _) => new MfaClaimConfig("amr", ["hwk", "otp", "mfa"]),
            (true, true) => new MfaClaimConfig("acr", ["urn:mfa", "urn:hwk"], issuedClaimValue: "urn:mfa"),
            (true, false) => new MfaClaimConfig("acr", ["urn:mfa", "urn:hwk"], ["https://external.idp"], "urn:mfa")
        };
        var config = new AuthenticationClaimConfig { Mfa = mfaConfig };
        using var fixture = new SignInFixture(config);

        await fixture.Manager.SignInWithClaimsAsync(fixture.User, null, [new Claim(AuthClaimTypes.AuthenticationMethods, MfaClaimValues.Amr)]);

        var signedIn = fixture.Http.User;
        signedIn.FindAll(AuthClaimTypes.AuthenticationMethods).Select(c => c.Value).Should().Equal(MfaClaimValues.Amr);
        if (expectedAcr == null)
            signedIn.FindAll("acr").Should().BeEmpty();
        else
            signedIn.FindAll("acr").Select(c => c.Value).Should().Equal(expectedAcr);
    }
}
