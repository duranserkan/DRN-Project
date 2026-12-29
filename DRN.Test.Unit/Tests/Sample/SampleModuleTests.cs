using DRN.Framework.SharedKernel;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Utils.Settings;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sample.Application.Services.SampleIdentity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Hosted;
using Sample.Hosted.Identity;
using Sample.Hosted.Settings;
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
        var logger = Substitute.For<ILogger<SampleSignInManager>>();
        context.ServiceCollection.AddSingleton(logger);

        using var scope = context.CreateScope();
        var services = scope.ServiceProvider;
        services.GetServices<IUserAdminRepository>().Should().ContainSingle().Which.Should().BeOfType<UserAdminRepository>();
        services.GetServices<InitialAdminRegistration>().Should().ContainSingle();
        services.GetServices<IUserProfileService>().Should().ContainSingle();
        var manager = services.GetRequiredService<SignInManager<SampleUser>>();
        manager.Should().BeOfType<SampleSignInManager>();
        manager.Logger.Should().BeSameAs(logger);
    }

    [Theory]
    [DataInlineUnit(1000 * 1024, true)]
    [DataInlineUnit(1000 * 1024 + 1, false)]
    public async Task Sample_Should_Limit_Multipart_Form_Fields_To_1000_KiB(
        DrnTestContextUnit context, int bytes, bool accepted, IAppSettings settings)
    {
        settings.Features.Returns(new DrnAppFeatures());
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
    [DataInlineUnit(null, null, "stamp", false, false, true, 1)]
    [DataInlineUnit("current", "current", "stamp", false, false, true, 1)]
    [DataInlineUnit("current", "current", "stamp", true, false, true, 2)]
    [DataInlineUnit("current", "current", "expired", false, false, false, 0)]
    [DataInlineUnit("revoked", "current", "stamp", false, false, false, 1)]
    [DataInlineUnit("current", "revoked", "stamp", false, false, false, 2)]
    [DataInlineUnit("revoked", null, "stamp", false, true, false, 1)]
    [DataInlineUnit(null, "revoked", "stamp", false, true, false, 2)]
    public async Task Cookie_Changes_Should_Share_Only_Equivalent_Generation_Checks(
        string? issued, string? replacement, string issuedStamp, bool generalValidator, bool inPlace, bool accepted, int lookups)
    {
        var user = new SampleUser();
        var store = Substitute.For<IUserEmailStore<SampleUser>, IUserSecurityStampStore<SampleUser>>();
        store.FindByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        store.GetEmailConfirmedAsync(user, Arg.Any<CancellationToken>()).Returns(true);
        ((IUserSecurityStampStore<SampleUser>)store).GetSecurityStampAsync(user, Arg.Any<CancellationToken>()).Returns("stamp");
        var admins = Substitute.For<IUserAdminRepository>();
        admins.IsCredentialCurrentAsync(user, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<string?>(1) != "revoked");
        var services = new ServiceCollection().AddLogging().AddSingleton<IUserStore<SampleUser>>(store).AddSingleton(admins);
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddIdentityApiEndpoints<SampleUser>();
        services.AddConfirmedEmailAuthentication<SampleUser>();
        services.AddScoped<IConfirmedEmailTicketValidator<SampleUser>, IdentitySessionValidator<SampleUser>>();
        services.AddScoped<IConfirmedEmailTicketValidator<SampleUser>, InitialAdminTicketValidator>();
        var host = Substitute.For<IConfirmedEmailTicketValidator<SampleUser>>();
        host.IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>()).Returns(true);
        if (generalValidator) services.AddSingleton(host);
        services.ConfigureApplicationCookie(options => options.Events.OnValidatePrincipal = context =>
        {
            var snapshot = context.HttpContext.Features.Get<IssuedCookie>()!;
            ReferenceEquals(snapshot.Original, context.Principal).Should().Be(!generalValidator);
            if (inPlace)
                ReplaceGeneration((ClaimsIdentity)context.Principal!.Identity!, replacement);
            else
                context.ReplacePrincipal(Principal(replacement, "stamp"));
            return Task.CompletedTask;
        });
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var scheme = IdentityConstants.ApplicationScheme;
        var options = provider.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        var now = DateTimeOffset.UtcNow;
        var properties = new AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now.AddMinutes(10) };
        var ticket = new AuthenticationTicket(Principal(issued, issuedStamp), properties, scheme);
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Headers.Cookie = $"{options.Cookie.Name}={options.TicketDataFormat.Protect(ticket)}";

        (await http.AuthenticateAsync(scheme)).Succeeded.Should().Be(accepted);
        await admins.Received(lookups).IsCredentialCurrentAsync(user, Arg.Any<string?>(), Arg.Any<CancellationToken>());
        if (generalValidator) await host.Received(2).IsCurrentAsync(user, Arg.Any<ClaimsPrincipal>());

        ClaimsPrincipal Principal(string? generation, string stamp)
        {
            var identity = new ClaimsIdentity(IdentityConstants.ApplicationScheme);
            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, user.Id));
            identity.AddClaim(new Claim(new IdentityOptions().ClaimsIdentity.SecurityStampClaimType, stamp));
            ReplaceGeneration(identity, generation);
            return new ClaimsPrincipal(identity);
        }
    }

    private static void ReplaceGeneration(ClaimsIdentity identity, string? generation)
    {
        if (identity.FindFirst(UserClaims.InitialAdminCredentialGeneration) is { } claim) identity.RemoveClaim(claim);
        if (generation != null) identity.AddClaim(new Claim(UserClaims.InitialAdminCredentialGeneration, generation));
    }

    [Theory]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, true)]
    [DataInlineUnit(false, false)]
    public void Hosted_Identity_Should_Apply_Confirmation_Settings(
        DrnTestContextUnit context, bool account, bool phone)
    {
        using var settings = SettingsProvider.Development();
        context.ServiceCollection.AddSampleHostedServices(settings);
        context.ServiceCollection.AddSingleton(new IdentityConfig { RequireConfirmedAccount = account, RequireConfirmedPhoneNumber = phone });

        var signIn = context.GetRequiredService<IOptions<IdentityOptions>>().Value.SignIn;
        signIn.RequireConfirmedAccount.Should().Be(account);
        signIn.RequireConfirmedPhoneNumber.Should().Be(phone);
    }

    [Theory]
    [DataInlineUnit((string?)null, (string?)null, "DRN.Sample.Identity")]
    [DataInlineUnit("", "   ", "DRN.Sample.Identity")]
    [DataInlineUnit("   ", "  DRN.Sample.Custom  ", "DRN.Sample.Custom")]
    public void AddSampleHostedServices_Should_Configure_DataProtection_Application_Discriminator_And_XmlEncryptor(
        DrnTestContextUnit context, string? thumbprint, string? applicationName, string expectedDiscriminator, IAppSettings settings)
    {
        settings.Features.Returns(new DrnAppFeatures());
        settings.GetValue<string>("DataProtection:ApplicationName").Returns(applicationName);
        settings.GetValue<string>("DataProtection:CertificateThumbprint").Returns(thumbprint);
        context.ServiceCollection.AddSampleHostedServices(settings);

        var dataProtectionOptions = context.GetRequiredService<IOptions<DataProtectionOptions>>().Value;
        dataProtectionOptions.ApplicationDiscriminator.Should().Be(expectedDiscriminator);

        var keyManagementOptions = context.GetRequiredService<IOptions<KeyManagementOptions>>().Value;
        keyManagementOptions.XmlEncryptor.Should().BeOfType<SampleXmlEncryptor>();
    }

    [Theory]
    [DataInlineUnit]
    public void AddSampleHostedServices_Should_Reject_Unknown_CertificateThumbprint_At_Registration(
        DrnTestContextUnit context, IAppSettings settings)
    {
        settings.Features.Returns(new DrnAppFeatures());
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
