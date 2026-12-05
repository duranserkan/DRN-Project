using DRN.Framework.Hosting.Identity;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.SharedKernel.Enums;
using MailKit.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public class SmtpEmailDeliveryTests
{
    [Theory]
    [DataInlineUnit(AppEnvironment.Development, "noreply@localhost", "localhost", 1025, SecureSocketOptions.None, true)]
    [DataInlineUnit(AppEnvironment.Development, "mailer@localhost", "localhost", 1025, SecureSocketOptions.None, false)]
    [DataInlineUnit(AppEnvironment.Development, "noreply@", "localhost", 1025, SecureSocketOptions.None, false)]
    [DataInlineUnit(AppEnvironment.Development, "noreply@[127.0.0.1]", "localhost", 1025, SecureSocketOptions.None, false)]
    [DataInlineUnit(AppEnvironment.Development, "noreply@localhost", "smtp.example.org", 25, SecureSocketOptions.None, false)]
    [DataInlineUnit(AppEnvironment.Staging, "noreply@localhost", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Staging, "noreply@example.org", "", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Staging, "noreply@example.org", "smtp.example.org", 0, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Staging, "noreply@example.org", "smtp.example.org", 587, SecureSocketOptions.StartTls, true)]
    [DataInlineUnit(AppEnvironment.Staging, "noreply+identity@example.org", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Staging, "NoReply@example.org", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Staging, "\"noreply\"@example.org", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Staging, "DRN <noreply@example.org>", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Production, "", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Production, "  ", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Production, "invalid", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Production, "noreply@dev.localhost", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Production, "noreply@example.org", "smtp.example.org", 587, SecureSocketOptions.StartTlsWhenAvailable, false)]
    [DataInlineUnit(AppEnvironment.Production, "noreply@example.org", "smtp.example.org", 587, SecureSocketOptions.Auto, false)]
    [DataInlineUnit(AppEnvironment.Production, "noreply@example.org", "localhost", 25, SecureSocketOptions.None, false)]
    [DataInlineUnit(AppEnvironment.Production, "accounts@example.org", "smtp.example.org", 465, SecureSocketOptions.SslOnConnect, false)]
    [DataInlineUnit(AppEnvironment.Production, "noreply@accounts.example.org", "smtp.example.org", 465, SecureSocketOptions.SslOnConnect, true)]
    public void Settings_Should_Validate_The_Environment_Policy(AppEnvironment environment, string sender,
        string host, int port, SecureSocketOptions security, bool valid)
    {
        var settings = new SmtpEmailSettings { FromAddress = sender, Host = host, Port = port, Security = security };
        Action validate = () => settings.Validate(environment == AppEnvironment.Development);
        if (valid)
            validate.Should().NotThrow();
        else
            validate.Should().Throw<ConfigurationException>();
    }

    [Theory]
    [DataInlineUnit("mailer", null, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(null, "fixture", SecureSocketOptions.StartTls, false)]
    [DataInlineUnit("mailer", "fixture", SecureSocketOptions.None, false)]
    [DataInlineUnit("mailer", "fixture", SecureSocketOptions.StartTls, true)]
    public void Credentials_Should_Require_A_Pair_And_Encryption(string? username, string? password,
        SecureSocketOptions security, bool valid)
    {
        var settings = new SmtpEmailSettings
        {
            Username = username, Password = password, Host = "localhost", Port = 1025,
            FromAddress = "noreply@localhost", Security = security
        };
        Action validate = () => settings.Validate(development: true);
        if (valid)
            validate.Should().NotThrow();
        else
            validate.Should().Throw<ConfigurationException>();
    }

    [Theory]
    [DataInlineUnit(AppEnvironment.Development, false, true, "", false)]
    [DataInlineUnit(AppEnvironment.Development, false, true, "noreply@example.org", true)]
    [DataInlineUnit(AppEnvironment.Staging, false, true, "noreply@localhost", false)]
    [DataInlineUnit(AppEnvironment.Production, true, false, "", false)]
    [DataInlineUnit(AppEnvironment.Production, false, true, "accounts@example.org", false)]
    [DataInlineUnit(AppEnvironment.Production, false, false, "", true)]
    [DataInlineUnit(AppEnvironment.Production, true, false, "noreply@example.org", true)]
    [DataInlineUnit(AppEnvironment.Production, false, true, "noreply@example.org", true)]
    [DataInlineUnit(AppEnvironment.Production, true, true, "noreply@example.org", true)]
    public async Task Startup_Should_Validate_Enabled_Smtp_And_Required_Confirmation(
        AppEnvironment environment, bool confirmation, bool smtpEnabled, string sender, bool valid)
    {
        var services = new ServiceCollection();
        var appSettings = Substitute.For<IAppSettings>();
        appSettings.IsDevelopmentEnvironment.Returns(environment == AppEnvironment.Development);
        services.AddSingleton(appSettings);
        services.AddSingleton(new SmtpEmailSettings
        {
            Enabled = smtpEnabled,
            Host = "smtp.example.org",
            Port = 587,
            FromAddress = sender
        });
        IdentityEmailDelivery.RegisterFallback(services);
        services.AddIdentityApiEndpoints<IdentityUser>(options => options.SignIn.RequireConfirmedEmail = confirmation);
        await using var provider = services.BuildServiceProvider();
        Func<Task> validate = () => IdentityEmailDelivery.ValidateAsync<IdentityUser>(provider);
        if (valid)
            await validate.Should().NotThrowAsync();
        else
            await validate.Should().ThrowAsync<ConfigurationException>().WithMessage("*Smtp:FromAddress*");
    }

    [Theory]
    [DataInlineUnit(null, false)]
    [DataInlineUnit("", false)]
    [DataInlineUnit("accounts@example.org", false)]
    [DataInlineUnit("noreply@example.org", true)]
    public async Task Development_Custom_Delivery_Should_Require_An_Explicit_Noreply_Sender(
        string? fromAddress, bool valid)
    {
        var services = new ServiceCollection();
        var appSettings = Substitute.For<IAppSettings>();
        appSettings.IsDevelopmentEnvironment.Returns(true);
        services.AddSingleton(appSettings);
        if (fromAddress != null)
            services.AddSingleton(new SmtpEmailSettings { FromAddress = fromAddress });
        IdentityEmailDelivery.RegisterFallback(services);
        services.AddIdentityApiEndpoints<IdentityUser>(options => options.SignIn.RequireConfirmedAccount = true);
        services.AddSingleton(Substitute.For<IEmailSender<IdentityUser>>());

        await using var provider = services.BuildServiceProvider();
        Func<Task> validate = () => IdentityEmailDelivery.ValidateAsync<IdentityUser>(provider);
        if (valid)
            await validate.Should().NotThrowAsync();
        else
            await validate.Should().ThrowAsync<ConfigurationException>().WithMessage("*Smtp:FromAddress*");
    }

    [Fact]
    public async Task Transport_Errors_Should_Omit_Recipient_Content_And_Inner_Exception()
    {
        IEmailSender sender = new SmtpEmailSender(new SmtpEmailSettings { FromAddress = "noreply@localhost" });
        Func<Task> send = () => sender.SendEmailAsync("<invalid personal address", "Confirmation", "private link");
        var error = await send.Should().ThrowAsync<InvalidOperationException>().WithMessage("Identity email delivery failed.");
        error.Which.InnerException.Should().BeNull();
    }

    [Fact]
    public void Smtp_Defaults_Should_Require_An_Explicit_Sender_And_StartTls()
    {
        var settings = new SmtpEmailSettings();
        settings.FromAddress.Should().BeEmpty();
        settings.Security.Should().Be(SecureSocketOptions.StartTls);
    }

    [Fact]
    public void Smtp_Credentials_And_Sender_Should_Be_Classified()
    {
        var type = typeof(SmtpEmailSettings);
        type.GetProperty(nameof(SmtpEmailSettings.FromAddress))!.IsDefined(typeof(PersonalAttribute)).Should().BeTrue();
        type.GetProperty(nameof(SmtpEmailSettings.Username))!.IsDefined(typeof(PersonalAttribute)).Should().BeTrue();
        type.GetProperty(nameof(SmtpEmailSettings.Password))!.GetCustomAttribute<SensitiveAttribute>()!.IsSensitive.Should().BeTrue();
    }
}
