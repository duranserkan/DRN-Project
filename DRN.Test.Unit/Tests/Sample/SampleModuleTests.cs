using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Framework.SharedKernel;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Scope;
using DRN.Framework.Utils.Settings;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Sample.Application.Services.SampleIdentity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted;
using Sample.Hosted.Identity;
using Sample.Infra.Databases.DrnDataProtection;
using Sample.Infra.Databases.SampleIdentity;
using Sample.Infra.Databases.SampleIdentity.Repositories;

namespace DRN.Test.Unit.Tests.Sample;

public class SampleModuleTests
{
    [Theory]
    [DataInlineUnit]
    public void AddSampleHostedServices_Should_Resolve_Identity_Services_Across_Modules(DrnTestContextUnit context)
    {
        context.AddToConfiguration("ConnectionStrings", nameof(SampleIdentityContext), "Host=localhost;Database=unused");
        using var settings = new AppSettings(context.BuildConfigurationRoot());
        context.ServiceCollection.AddSampleHostedServices(settings);

        using var scope = context.CreateScope();
        var services = scope.ServiceProvider;
        services.GetServices<IUserAdminRepository>().Should().ContainSingle().Which.Should().BeOfType<UserAdminRepository>();
        services.GetServices<InitialAdminRegistration>().Should().ContainSingle();
        services.GetServices<IUserProfileService>().Should().ContainSingle();
    }

    [Theory]
    [DataInlineUnit(1000 * 1024, true)]
    [DataInlineUnit(1000 * 1024 + 1, false)]
    public async Task Sample_Should_Limit_Multipart_Form_Fields_To_1000_KiB(
        DrnTestContextUnit context, int bytes, bool accepted, IAppSettings settings)
    {
        settings.Features.Returns(new DrnAppFeatures());
        settings.GetAppSpecificName("DataProtection").Returns("_Sample.DataProtection.Unit");
        context.ServiceCollection.AddSampleHostedServices(settings);

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(new string('x', bytes)), "field");
        var http = new DefaultHttpContext { FormOptions = context.GetRequiredService<IOptions<FormOptions>>().Value };
        http.Request.ContentType = form.Headers.ContentType!.ToString();
        http.Request.Body = await form.ReadAsStreamAsync();

        if (accepted)
            (await http.Request.ReadFormAsync())["field"].ToString().Length.Should().Be(bytes);
        else
        {
            Func<Task> read = () => http.Request.ReadFormAsync();
            await read.Should().ThrowAsync<InvalidDataException>();
        }
    }

    [Fact]
    public void Sample_Should_Keep_The_Bootstrap_Validator_When_A_Host_Validator_Is_Already_Registered()
    {
        var hostValidator = Substitute.For<IConfirmedEmailTicketValidator<SampleUser>>();
        var services = new ServiceCollection().AddSingleton(hostValidator).AddSingleton(Substitute.For<IUserAdminRepository>());
        services.AddServicesWithAttributes(typeof(InitialAdminTicketValidator).Assembly);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var validators = scope.ServiceProvider.GetServices<IConfirmedEmailTicketValidator<SampleUser>>().ToArray();
        validators.Should().HaveCount(2);
        validators[0].Should().BeSameAs(hostValidator);
        validators[1].Should().BeOfType<InitialAdminTicketValidator>();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public void Required_Email_Confirmation_Should_Resolve_Only_A_Configured_Sender(
        DrnTestContextUnit context, bool hasTransport, IAppSettings settings)
    {
        settings.Features.Returns(new DrnAppFeatures());
        context.ServiceCollection.AddSampleHostedServices(settings);
        if (hasTransport)
            context.ServiceCollection.AddSingleton(Substitute.For<Microsoft.AspNetCore.Identity.UI.Services.IEmailSender>());

        Action resolve = () => context.GetRequiredService<IEmailSender<SampleUser>>();
        if (!hasTransport)
            resolve.Should().Throw<ConfigurationException>().WithMessage("*email sender*");
        else
            resolve.Should().NotThrow();
    }

    [Theory]
    [DataInlineUnit]
    public void AddSampleHostedServices_Should_Expose_Cookie_ClaimsIssuer_Through_ScopedUser_And_ScopeContext(
        DrnTestContextUnit context, IAppSettings settings, IScopedLog scopedLog)
    {
        settings.Features.Returns(new DrnAppFeatures());
        settings.ApplicationName.Returns("sample issuer");
        settings.GetAppSpecificName("Identity").Returns("_SampleIssuer.Identity.Unit");
        context.ServiceCollection.AddSampleHostedServices(settings);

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

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("")]
    [DataInlineUnit("   ")]
    public void AddSampleHostedServices_Should_Configure_DataProtection_Application_Discriminator_And_XmlEncryptor(
        DrnTestContextUnit context, string? thumbprint, IAppSettings settings)
    {
        settings.Features.Returns(new DrnAppFeatures());
        settings.GetAppSpecificName("DataProtection").Returns("_SampleIssuer.DataProtection.Unit");
        settings.GetValue<string>("DataProtection:CertificateThumbprint").Returns(thumbprint);
        context.ServiceCollection.AddSampleHostedServices(settings);

        var dataProtectionOptions = context.GetRequiredService<IOptions<DataProtectionOptions>>().Value;
        dataProtectionOptions.ApplicationDiscriminator.Should().Be("DRN.Sample.Identity");

        var keyManagementOptions = context.GetRequiredService<IOptions<KeyManagementOptions>>().Value;
        keyManagementOptions.XmlEncryptor.Should().BeOfType<SampleXmlEncryptor>();

        context.ServiceCollection.Should().Contain(descriptor =>
            descriptor.ServiceType == typeof(IUserStore<SampleUser>) &&
            descriptor.ImplementationType == typeof(DrnProtectedUserStore<SampleUser, IdentityRole, SampleIdentityContext, string>));
    }

    [Theory]
    [DataInlineUnit]
    public void AddSampleHostedServices_Should_Reject_Unknown_CertificateThumbprint_At_Registration(
        DrnTestContextUnit context, IAppSettings settings)
    {
        settings.Features.Returns(new DrnAppFeatures());
        settings.GetAppSpecificName("DataProtection").Returns("_SampleIssuer.DataProtection.Unit");
        const string thumbprint = "0123456789ABCDEF0123456789ABCDEF01234567";
        settings.GetValue<string>("DataProtection:CertificateThumbprint").Returns($"  {thumbprint}  ");

        var register = () => context.ServiceCollection.AddSampleHostedServices(settings);

        register.Should().Throw<InvalidOperationException>().WithMessage($"*'{thumbprint}'*");
    }

    [Theory]
    [DataInlineUnit]
    public void AddSampleHostedServices_Should_Throw_ConfigurationException_When_Features_Is_Null(
        DrnTestContextUnit context, IAppSettings settings)
    {
        settings.Features.Returns((DrnAppFeatures)null!);
        var act = () => context.ServiceCollection.AddSampleHostedServices(settings);

        act.Should().Throw<ConfigurationException>()
            .WithMessage("DrnAppFeatures configuration is required for security settings.");
    }
}
