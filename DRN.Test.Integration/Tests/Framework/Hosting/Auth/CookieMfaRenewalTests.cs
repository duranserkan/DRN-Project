using System.Security.Claims;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Sample.Hosted.Controllers.User;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class CookieMfaRenewalTests
{
    [Theory]
    [DataInline(false, false)]
    [DataInline(true, false)]
    [DataInline(false, true)]
    [DataInline(true, true)]
    public async Task Cookie_Renewal_Should_Preserve_Ephemeral_Custom_Mfa_Only_With_The_Original_Stamp(
        DrnTestContext context, bool explicitRefresh, bool rotateStamp)
    {
        var config = new AuthenticationClaimConfig { Subject = new("uid"), Mfa = new("permission", "mfa") };
        var hostValidations = 0;
        var refreshes = 0;
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services =>
            {
                services.AddSingleton(config);
                services.AddScoped(_ => new CookieAuthenticationEvents
                {
                    OnValidatePrincipal = cookie =>
                    {
                        hostValidations++;
                        return SecurityStampValidator.ValidatePrincipalAsync(cookie);
                    }
                });
                services.ConfigureApplicationCookie(options => options.EventsType = typeof(CookieAuthenticationEvents));
                services.Configure<SecurityStampValidatorOptions>(options => options.OnRefreshingPrincipal = refresh =>
                {
                    refreshes++;
                    var refreshedIdentity = (refresh.NewPrincipal?.Identity).Should().BeOfType<ClaimsIdentity>().Which;
                    refreshedIdentity.AddClaim(new Claim("custom-hook", "called"));
                    return Task.CompletedTask;
                });
                services.PostConfigure<SecurityStampValidatorOptions>(options =>
                    options.ValidationInterval = explicitRefresh ? TimeSpan.MaxValue : TimeSpan.Zero);
            }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient();
        using var scope = application.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var signInManager = scope.ServiceProvider.GetRequiredService<SignInManager<SampleUser>>();
        var email = $"cookie-mfa-{Guid.NewGuid():N}@example.com";
        var user = new SampleUser { UserName = email, Email = email, EmailConfirmed = true };
        (await userManager.CreateAsync(user)).Succeeded.Should().BeTrue();
        (await userManager.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
        (await userManager.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();

        var principal = await signInManager.CreateUserPrincipalAsync(user);
        principal.HasClaim(config.Mfa.ClaimType, config.Mfa.ClaimValue).Should().BeFalse();
        var identity = (ClaimsIdentity)principal.Identity!;
        identity.AddClaim(new Claim(config.Mfa.ClaimType, config.Mfa.ClaimValue, ClaimValueTypes.String, "trusted-issuer"));
        identity.AddClaim(new Claim(config.Mfa.ClaimType, "admin"));
        identity.AddClaim(new Claim("amr", "pwd"));
        identity.AddClaim(new Claim("amr", "mfa"));
        identity.AddClaim(new Claim("auth_time", "1700000000", ClaimValueTypes.Integer64, "trusted-issuer"));

        var cookieOptions = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme);
        var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties
        {
            IssuedUtc = DateTimeOffset.UtcNow.AddMinutes(-1),
            ExpiresUtc = DateTimeOffset.UtcNow.AddHours(1)
        }, IdentityConstants.ApplicationScheme);
        var renewal = new CookieValidatePrincipalContext(httpContext,
            new AuthenticationScheme(IdentityConstants.ApplicationScheme, null, typeof(CookieAuthenticationHandler)),
            cookieOptions, ticket);
        if (rotateStamp)
            (await userManager.UpdateSecurityStampAsync(user)).Succeeded.Should().BeTrue();

        ClaimsPrincipal renewed;
        signInManager.Context = httpContext;
        if (explicitRefresh)
        {
            httpContext.Request.Headers.Cookie = PageTestHelper.CookieHeader(cookieOptions, ticket);
            await signInManager.RefreshSignInAsync(user);
            if (rotateStamp)
            {
                var deletion = SetCookieHeaderValue.Parse(httpContext.Response.Headers.SetCookie.Single()!);
                deletion.Name.Value.Should().Be(cookieOptions.Cookie.Name);
                deletion.Value.Value.Should().BeNullOrEmpty();
                deletion.Expires.Should().Be(DateTimeOffset.UnixEpoch);
                httpContext.User.Identities.Should().NotContain(identity => identity.IsAuthenticated);
                return;
            }
            httpContext.Response.Headers.SetCookie.ToString().Should().NotBeNullOrEmpty();
            renewed = httpContext.User;
        }
        else
        {
            IdentityApplicationCookieEvents.RecordSessionStart(ticket.Properties, TimeProvider.System);
            await cookieOptions.Events.ValidatePrincipal(renewal);
            hostValidations.Should().Be(rotateStamp ? 0 : 1);
            refreshes.Should().Be(rotateStamp ? 0 : 1);
            if (rotateStamp)
            {
                renewal.Principal.Should().BeNull();
                renewal.ShouldRenew.Should().BeFalse();
                return;
            }
            renewal.ShouldRenew.Should().BeTrue();
            renewal.Principal.Should().NotBeNull();
            renewed = renewal.Principal!;
            renewed.HasClaim("custom-hook", "called").Should().BeTrue();
        }
        renewed.Should().NotBeSameAs(principal);
        renewed.FindAll(config.Mfa.ClaimType).Select(c => c.Value).Should().Equal(config.Mfa.ClaimValue);
        renewed.FindAll("amr").Select(c => c.Value).Should().BeEquivalentTo("pwd", "mfa");
        var authenticationTime = renewed.FindAll("auth_time").Should().ContainSingle().Which;
        authenticationTime.Value.Should().Be("1700000000");
        authenticationTime.Issuer.Should().Be("trusted-issuer");
        MfaAuthorization.IsMfaSatisfied(renewed, config, new MfaExemptionOptions(), null, null)
            .Should().BeTrue();
        httpContext.User = renewed;
        var controller = new SampleIdentityManagementController { ControllerContext = new ControllerContext { HttpContext = httpContext } };
        var rejected = await controller.TwoFactorAuth(new TwoFactorRequest { ResetSharedKey = true });
        rejected.Should().BeOfType<ValidationProblem>().Which.ProblemDetails.Errors.Should().ContainKey("RequiresTwoFactor");
        (await userManager.GetTwoFactorEnabledAsync(user)).Should().BeTrue();
    }
}
