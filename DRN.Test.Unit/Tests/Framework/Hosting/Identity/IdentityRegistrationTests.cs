using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public class IdentityRegistrationTests
{
    [Fact]
    public void DrnIdentityDefaults_Should_Isolate_Options_Per_Host()
    {
        var firstHostOptions = new IdentityOptions();
        var secondHostOptions = new IdentityOptions();
        DrnIdentityDefaults.ApplyDefaults(firstHostOptions);
        DrnIdentityDefaults.ApplyDefaults(secondHostOptions);

        firstHostOptions.Lockout.MaxFailedAccessAttempts = 99;
        firstHostOptions.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromHours(2);
        firstHostOptions.Password.RequiredLength = 32;
        firstHostOptions.User.RequireUniqueEmail = false;

        secondHostOptions.Lockout.MaxFailedAccessAttempts.Should().Be(5);
        secondHostOptions.Lockout.DefaultLockoutTimeSpan.Should().Be(TimeSpan.FromMinutes(5));
        secondHostOptions.Password.RequiredLength.Should().Be(DrnIdentityDefaults.MinPasswordLength);
        secondHostOptions.User.RequireUniqueEmail.Should().BeTrue();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public void Required_Email_Confirmation_Should_Resolve_Only_A_Configured_Sender(DrnTestContextUnit context, bool hasTransport)
    {
        context.ServiceCollection.AddDrnIdentity<IdentityUser>();
        context.ServiceCollection.Configure<IdentityOptions>(options => options.SignIn.RequireConfirmedAccount = true);
        if (hasTransport)
            context.ServiceCollection.AddSingleton(Substitute.For<Microsoft.AspNetCore.Identity.UI.Services.IEmailSender>());

        Action resolve = () => context.GetRequiredService<IEmailSender<IdentityUser>>();
        if (!hasTransport)
            resolve.Should().Throw<ConfigurationException>().WithMessage("*email sender*");
        else
            resolve.Should().NotThrow();
    }

    [Theory]
    [DataInlineUnit]
    public void Application_Cookie_Should_Expose_ClaimsIssuer_Through_ScopedUser_And_ScopeContext(
        DrnTestContextUnit context, IAppSettings settings, IScopedLog scopedLog)
    {
        settings.Features.Returns(new DrnAppFeatures());
        settings.ApplicationName.Returns("sample issuer");
        settings.GetAppSpecificName("Identity").Returns("_SampleIssuer.Identity.Unit");
        context.ServiceCollection.AddSingleton(settings);
        context.ServiceCollection.AddDrnIdentity<IdentityUser>();

        var cookieOptions = context.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        cookieOptions.ClaimsIssuer.Should().Be("SampleIssuer");
        cookieOptions.Cookie.Name.Should().Be("_SampleIssuer.Identity.Unit");
        cookieOptions.ExpireTimeSpan.Should().Be(TimeSpan.FromHours(24));
        cookieOptions.SlidingExpiration.Should().BeTrue();
        cookieOptions.Cookie.HttpOnly.Should().BeTrue();
        cookieOptions.Cookie.IsEssential.Should().BeTrue();
        cookieOptions.Cookie.SecurePolicy.Should().Be(CookieSecurePolicy.SameAsRequest);
        cookieOptions.ReturnUrlParameter.Should().Be("ReturnUrl");

        var claimsIssuer = cookieOptions.ClaimsIssuer!;
        var claim = new Claim(ClaimTypes.NameIdentifier, "user-42", ClaimValueTypes.String, claimsIssuer);
        var identity = new ClaimsIdentity([claim], IdentityConstants.ApplicationScheme);
        var scopedUser = ScopedUser.FromClaimsPrincipal(new ClaimsPrincipal(identity));
        ScopeContext.InitializeForTest(context, scopedLog: scopedLog, scopedUser: scopedUser);

        scopedUser.Authenticated.Should().BeTrue();
        scopedUser.Id.Should().Be("user-42");
        scopedUser.IdClaim!.Issuer.Should().Be(claimsIssuer);
        scopedUser.ClaimExists(ClaimTypes.NameIdentifier, claimsIssuer).Should().BeTrue();
        scopedUser.ClaimExists(ClaimTypes.NameIdentifier, "another issuer").Should().BeFalse();
        scopedUser.GetClaimParameter<string>(ClaimTypes.NameIdentifier, "another issuer").Should().BeNull();
        ScopeContext.User.Should().BeSameAs(scopedUser);
        ScopeContext.UserId.Should().Be("user-42");
        ScopeContext.GetClaimParameter<string>(ClaimTypes.NameIdentifier, claimsIssuer).Should().Be("user-42");
        ScopeContext.GetClaimParameter<string>(ClaimTypes.NameIdentifier, "another issuer").Should().BeNull();
    }
}
