using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.SharedKernel.Enums;
using MailKit.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.Extensions.Hosting;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public class SmtpEmailDeliveryTests
{
    [Theory]
    [DataInlineUnit(false, false, false, false, true)]
    [DataInlineUnit(false, false, true, false, false)]
    [DataInlineUnit(false, false, true, true, true)]
    [DataInlineUnit(true, false, false, false, true)]
    [DataInlineUnit(true, true, false, false, false)]
    [DataInlineUnit(true, false, true, false, false)]
    [DataInlineUnit(true, true, true, true, true)]
    public async Task Identity_Startup_Should_Require_A_Non_Generic_Sender_For_Factor_Mail(
        bool fullRegistration, bool recovery, bool notices, bool customTransport, bool valid)
    {
        var services = new ServiceCollection();
        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns(Environments.Development);
        services.AddSingleton(environment);
        if (fullRegistration)
            services.AddDrnIdentity<IdentityUser>();
        else
            services.AddDrnIdentityApiEndpoints<IdentityUser>();
        services.Configure<DrnIdentityOptions>(options =>
        {
            options.AuthenticatorRecoveryRole = recovery ? "admin" : null;
            options.NotifyFactorChanges = notices;
        });
        services.AddSingleton(Substitute.For<IEmailSender<IdentityUser>>());
        if (customTransport) services.AddScoped(_ => Substitute.For<IEmailSender>());
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        Func<Task> validate = async () =>
        {
            foreach (var check in provider.GetServices<IDrnStartupCheck>())
                await check.ValidateAsync(TestContext.Current.CancellationToken);
        };
        if (valid)
            await validate.Should().NotThrowAsync();
        else
            await validate.Should().ThrowAsync<ConfigurationException>().WithMessage("*SMTP*");
    }

    [Theory]
    [DataInlineUnit(AppEnvironment.Development, "noreply@localhost", "localhost", 1025, SecureSocketOptions.None, true)]
    [DataInlineUnit(AppEnvironment.Development, "noreply@localhost", "127.0.0.1", 1025, SecureSocketOptions.None, true)]
    [DataInlineUnit(AppEnvironment.Development, "noreply@localhost", "::1", 1025, SecureSocketOptions.None, true)]
    [DataInlineUnit(AppEnvironment.Development, "mailer@localhost", "localhost", 1025, SecureSocketOptions.None, true)]
    [DataInlineUnit(AppEnvironment.Production, "noreply@localhost.localdomain", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Staging, "noreply@example.org.", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Staging, "noreply@example.org", "smtp.example.org", 65536, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Development, "noreply@", "localhost", 1025, SecureSocketOptions.None, false)]
    [DataInlineUnit(AppEnvironment.Development, "@localhost", "localhost", 1025, SecureSocketOptions.None, false)]
    [DataInlineUnit(AppEnvironment.Development, "a@b@localhost", "localhost", 1025, SecureSocketOptions.None, false)]
    [DataInlineUnit(AppEnvironment.Development, "user name@localhost", "localhost", 1025, SecureSocketOptions.None, false)]
    [DataInlineUnit(AppEnvironment.Development, "noreply@[127.0.0.1]", "localhost", 1025, SecureSocketOptions.None, false)]
    [DataInlineUnit(AppEnvironment.Development, "noreply@localhost", "smtp.example.org", 25, SecureSocketOptions.None, false)]
    [DataInlineUnit(AppEnvironment.Staging, "noreply@localhost", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Development, "noreply@printer.local", "localhost", 1025, SecureSocketOptions.None, true)]
    [DataInlineUnit(AppEnvironment.Staging, "noreply@printer.local", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Production, "noreply@printer.LOCAL", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Staging, "noreply@example.org", "", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Staging, "noreply@example.org", "smtp.example.org", 0, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Staging, "noreply@example.org", "smtp.example.org", 587, SecureSocketOptions.StartTls, true)]
    [DataInlineUnit(AppEnvironment.Staging, "noreply+identity@example.org", "smtp.example.org", 587, SecureSocketOptions.StartTls, true)]
    [DataInlineUnit(AppEnvironment.Staging, "NoReply@example.org", "smtp.example.org", 587, SecureSocketOptions.StartTls, true)]
    [DataInlineUnit(AppEnvironment.Staging, "\"noreply\"@example.org", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Staging, "DRN <noreply@example.org>", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Production, "", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Production, "  ", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Production, "invalid", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Production, "noreply@dev.localhost", "smtp.example.org", 587, SecureSocketOptions.StartTls, false)]
    [DataInlineUnit(AppEnvironment.Production, "noreply@example.org", "smtp.example.org", 587, SecureSocketOptions.StartTlsWhenAvailable, false)]
    [DataInlineUnit(AppEnvironment.Production, "noreply@example.org", "smtp.example.org", 587, SecureSocketOptions.Auto, false)]
    [DataInlineUnit(AppEnvironment.Production, "noreply@example.org", "localhost", 25, SecureSocketOptions.None, false)]
    [DataInlineUnit(AppEnvironment.Production, "accounts@example.org", "smtp.example.org", 465, SecureSocketOptions.SslOnConnect, true)]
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
    [DataInlineUnit(AppEnvironment.Production, false, true, "DRN <accounts@example.org>", false)]
    [DataInlineUnit(AppEnvironment.Production, false, true, "accounts@example.org", true)]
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
    [DataInlineUnit(AppEnvironment.Development, true, false, null, null)]
    [DataInlineUnit(AppEnvironment.Development, false, false, "", null)]
    [DataInlineUnit(AppEnvironment.Development, true, false, "accounts@example.org", null)]
    [DataInlineUnit(AppEnvironment.Staging, true, false, null, null)]
    [DataInlineUnit(AppEnvironment.Staging, false, false, null, null)]
    [DataInlineUnit(AppEnvironment.Production, true, false, null, null)]
    [DataInlineUnit(AppEnvironment.Production, false, false, "noreply@localhost", null)]
    [DataInlineUnit(AppEnvironment.Development, true, true, "noreply@localhost", "Smtp:Host")]
    [DataInlineUnit(AppEnvironment.Staging, false, true, "noreply@localhost", "Smtp:FromAddress")]
    [DataInlineUnit(AppEnvironment.Production, false, true, "noreply@example.org", "Smtp:Host")]
    public async Task Custom_Delivery_Without_Enabled_Smtp_Should_Pass_While_Enabled_Smtp_Still_Validates(
        AppEnvironment environment, bool typedSender, bool enableSmtp, string? fromAddress, string? invalidSetting)
    {
        var services = new ServiceCollection();
        var appSettings = Substitute.For<IAppSettings>();
        appSettings.IsDevelopmentEnvironment.Returns(environment == AppEnvironment.Development);
        services.AddSingleton(appSettings);
        if (fromAddress != null)
            services.AddSingleton(new SmtpEmailSettings { Enabled = enableSmtp, FromAddress = fromAddress });
        IdentityEmailDelivery.RegisterFallback(services);
        services.AddIdentityApiEndpoints<IdentityUser>(options => options.SignIn.RequireConfirmedAccount = true);
        if (typedSender)
            services.AddSingleton(Substitute.For<IEmailSender<IdentityUser>>());
        else
            services.AddSingleton(Substitute.For<IEmailSender>());

        await using var provider = services.BuildServiceProvider();
        Func<Task> validate = () => IdentityEmailDelivery.ValidateAsync<IdentityUser>(provider);
        if (invalidSetting == null)
            await validate.Should().NotThrowAsync();
        else
            await validate.Should().ThrowAsync<ConfigurationException>().WithMessage($"*{invalidSetting}*");
    }

    [Fact]
    public async Task RegisterFallback_Should_Wire_Smtp_Transport_When_Smtp_Is_Enabled()
    {
        var services = new ServiceCollection();
        var appSettings = Substitute.For<IAppSettings>();
        appSettings.IsDevelopmentEnvironment.Returns(true);
        services.AddSingleton(appSettings);
        services.AddSingleton(new SmtpEmailSettings
        {
            Enabled = true,
            Host = "localhost",
            Port = 1025,
            FromAddress = "accounts@localhost",
            Security = SecureSocketOptions.None
        });
        IdentityEmailDelivery.RegisterFallback(services);
        services.AddIdentityApiEndpoints<IdentityUser>(options => options.SignIn.RequireConfirmedEmail = true);
        services.Configure<IdentityConfirmationOptions>(options => options.ResendDeliveryTimeout = TimeSpan.FromSeconds(12));

        await using var provider = services.BuildServiceProvider();
        var sender = provider.GetRequiredService<IEmailSender<IdentityUser>>();
        sender.Should().BeOfType<IdentityMessageSender<IdentityUser>>().Which.UsesSmtpTransport.Should().BeTrue();
        await IdentityEmailDelivery.ValidateAsync<IdentityUser>(provider);
    }

    [Theory]
    [DataInlineUnit("<invalid personal address")]
    [DataInlineUnit("Support <recipient@example.org>")]
    [DataInlineUnit("recipient@example.org (Support)")]
    [DataInlineUnit("recipient@example.org\t")]
    public async Task Invalid_Recipients_Should_Fail_Before_Connect_With_Sanitized_Diagnostics(string recipient)
    {
        var sender = new SmtpEmailSender(new SmtpEmailSettings { FromAddress = "noreply@localhost" },
            new HttpContextAccessor(), TimeSpan.FromSeconds(30));
        Func<Task> send = () => sender.SendEmailAsync(recipient, "Confirmation", "private link");
        var error = await send.Should().ThrowAsync<SmtpDeliveryException>().WithMessage("Identity email delivery failed.");
        error.Which.Stage.Should().Be(SmtpDeliveryStage.Compose);
        error.Which.InnerException.Should().BeNull();
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Delivery_Should_Preserve_Request_And_Shutdown_Cancellation(bool cancelRequest)
    {
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Returns(new CancellationToken(!cancelRequest));
        await using var services = new ServiceCollection().AddSingleton(lifetime).BuildServiceProvider();
        var httpContext = new DefaultHttpContext
        {
            RequestServices = services,
            RequestAborted = new CancellationToken(cancelRequest)
        };
        var accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(httpContext);
        var sender = new SmtpEmailSender(new SmtpEmailSettings(), accessor, TimeSpan.FromSeconds(30));
        Func<Task> send = () => IdentityEmailDelivery.SendAsync(httpContext,
            () => cancelRequest ? sender.SendEmailAsync("recipient@example.org", "Confirmation", "link")
                : Task.FromCanceled(lifetime.ApplicationStopping));
        await send.Should().ThrowAsync<OperationCanceledException>();

        const string address = "owner@example.test";
        const string code = "fixture-approval-code";
        var canceled = cancelRequest ? httpContext.RequestAborted : lifetime.ApplicationStopping;
        var transport = Substitute.For<IEmailSender>();
        transport.SendEmailAsync(address, "Replace your authenticator", Arg.Any<string>()).Returns(call =>
            Task.FromException(new OperationCanceledException(call.ArgAt<string>(2), new InvalidOperationException(address), canceled)));
        Func<Task> sendApproval = () => IdentityEmailDelivery.SendAsync(httpContext,
            () => AuthenticatorRecovery<IdentityUser>.SendApprovalAsync(transport, address, code));

        var failure = (await sendApproval.Should().ThrowAsync<OperationCanceledException>()).Which;
        failure.CancellationToken.Should().Be(canceled);
        failure.InnerException.Should().BeNull();
        failure.ToString().Should().NotContain(code).And.NotContain(address);
    }

    [Fact]
    public async Task Sender_Timeout_Should_Be_A_Sanitized_Delivery_Failure()
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        Func<Task> send = () => IdentityEmailDelivery.SendAsync(http, () => Task.FromCanceled(new CancellationToken(true)));

        var failure = (await send.Should().ThrowAsync<SmtpDeliveryException>()).Which;
        failure.Stage.Should().Be(SmtpDeliveryStage.Send);
        failure.InnerException.Should().BeNull();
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
