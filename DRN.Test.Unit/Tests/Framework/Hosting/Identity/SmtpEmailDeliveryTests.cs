using System.Collections.Concurrent;
using System.Text.Json;
using DRN.Framework.Hosting;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.SharedKernel.Enums;
using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Logging.Diagnostics;
using DRN.Test.Unit.Tests.Framework.Utils.Logging;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute.Extensions;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Identity;

public class SmtpEmailDeliveryTests
{
    [Theory]
    [DataInlineUnit("account-42")]
    [DataInlineUnit("184297")]
    [DataInlineUnit("00000000-0000-0000-0000-000000000042")]
    [DataInlineUnit("-42")]
    [DataInlineUnit("12-34")]
    public void Email_Change_Capture_Should_Keep_The_Account_Id_And_Protect_The_Recipient_And_Stamp(string id)
    {
        var key = new RegistrationEmailKey(typeof(SampleUser), new HostString("example.test"), null, "tenant-1",
            "PRIVATE@EXAMPLE.TEST", false, id) { SecurityStamp = "stamp-probe" };

        var capture = DiagnosticTestSupport.Policy().Capture("Delivery", key);

        var fields = JsonSerializer.SerializeToElement(capture.Value);
        fields.GetProperty("ChangeUserId").GetString().Should().Be(id);
        fields.GetProperty("StoreUserId").GetString().Should().Be(ScopedLogConventions.IgnoredLogValue);
        fields.GetProperty("Tenant").GetString().Should().Be("tenant-1");
        fields.GetProperty("NormalizedEmail").GetString().Should().Be(DiagnosticSanitizer.Redacted);
        fields.TryGetProperty("SecurityStamp", out _).Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("")]
    [DataInlineUnit("   ")]
    [DataInlineUnit("private-id@example.test")]
    public void Email_Change_Capture_Should_Omit_Blank_And_Email_Based_Store_Ids(string? id)
    {
        var key = new RegistrationEmailKey(typeof(SampleUser), new HostString("example.test"), null, null,
            "PRIVATE@EXAMPLE.TEST", false, id);
        key.ChangeUserId.Should().BeNull();
        var fields = JsonSerializer.SerializeToElement(DiagnosticTestSupport.Policy().Capture("Delivery", key).Value);
        fields.GetProperty("StoreUserId").GetString().Should().Be(ScopedLogConventions.IgnoredLogValue);
        fields.GetProperty("ChangeUserId").ValueKind.Should().Be(JsonValueKind.Null);
        if (!string.IsNullOrWhiteSpace(id)) fields.GetRawText().Should().NotContain(id);
    }

    [Theory]
    [DataInlineUnit(DrnAppFeatures.DefaultSeedKey)]
    [DataInlineUnit(DrnAppFeatures.SampleSeedKey)]
    [DataInlineUnit("weak")]
    public async Task Standalone_Identity_Should_Reject_Public_Or_Weak_Seeds(string seed)
    {
        var services = new ServiceCollection().AddOptions();
        services.AddSingleton<IAppSecuritySettings>(new AppSecuritySettings(new DrnAppFeatures { SeedKey = seed }));
        await using var provider = services.BuildServiceProvider();
        var check = new IdentityStorageCheck<IdentityUser>(provider);
        Func<Task> validate = () => check.ValidateAsync(TestContext.Current.CancellationToken);
        var failure = await validate.Should().ThrowAsync<ConfigurationException>().WithMessage("*private*seed*");
        failure.Which.Message.Should().NotContain(seed);
    }

    [Fact]
    public async Task Unknown_Recovery_Address_Should_Skip_Delivery_Without_A_Warning()
    {
        using var users = IdentityUnitTestSupport.CreateUserManager();
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        const string email = "unknown@example.com";
        users.FindByEmailAsync(email).Returns((SampleUser?)null);
        var skipped = await IdentityPasswordRecovery.DeliverCodeAsync(new DefaultHttpContext(), users, sender, email);
        skipped.Delivered.Should().BeFalse();
        skipped.Warning.Should().BeNull();
        sender.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task Production_Identity_Should_Reject_Unconfigured_Key_Storage()
    {
        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns(Environments.Production);
        var services = new ServiceCollection();
        services.AddSingleton(environment);
        services.AddDataProtection();
        await using var provider = services.BuildServiceProvider();
        var check = new IdentityStorageCheck<IdentityUser>(provider);
        Func<Task> validate = () => check.ValidateAsync(TestContext.Current.CancellationToken);
        await validate.Should().ThrowAsync<ConfigurationException>().WithMessage("*Data Protection*");
    }

    [Theory]
    [DataInlineUnit("plaintext", "*Data Protection*")]
    [DataInlineUnit("ephemeral", "*Data Protection*")]
    [DataInlineUnit("missing-attempts", "*attempt store*")]
    [DataInlineUnit("missing-staging", "*staged updates*")]
    public async Task Production_Identity_Should_Reject_Incomplete_Storage(string missing, string expected)
    {
        var services = new ServiceCollection();
        services.Configure<KeyManagementOptions>(keys =>
        {
            keys.XmlRepository = Substitute.For<IXmlRepository>();
            keys.XmlEncryptor = missing == "plaintext" ? new NullXmlEncryptor() : Substitute.For<IXmlEncryptor>();
        });
        services.AddSingleton<IDataProtectionProvider>(missing == "ephemeral"
            ? new EphemeralDataProtectionProvider() : Substitute.For<IDataProtectionProvider>());
        services.AddScoped<IUserStore<IdentityUser>>(_ => missing switch
        {
            "missing-attempts" => Substitute.For<IStagedIdentityStore<IdentityUser>>(),
            "missing-staging" => Substitute.For<IIdentityAttemptStore<IdentityUser>>(),
            _ => Substitute.For<IIdentityAttemptStore<IdentityUser>, IStagedIdentityStore<IdentityUser>>()
        });
        await using var provider = services.BuildServiceProvider();
        var check = new IdentityStorageCheck<IdentityUser>(provider);
        Func<Task> validate = () => check.ValidateAsync(TestContext.Current.CancellationToken);
        await validate.Should().ThrowAsync<ConfigurationException>().WithMessage(expected);
    }

    [Fact]
    public async Task Storage_Validation_Should_Run_Once_Across_Both_Startup_Paths()
    {
        var services = new ServiceCollection();
        var validations = 0;
        services.AddDrnIdentityApiEndpoints<IdentityUser>();
        services.Configure<DrnIdentityOptions>(options => options.ValidateDataProtection = _ => validations++);
        services.AddScoped<IUserStore<IdentityUser>>(_ => Substitute.For<IIdentityAttemptStore<IdentityUser>, IStagedIdentityStore<IdentityUser>>());
        await using var provider = services.BuildServiceProvider();
        var check = provider.GetServices<IDrnStartupCheck>().OfType<IdentityStorageCheck<IdentityUser>>().Single();
        var hosted = provider.GetServices<IHostedService>().OfType<IdentityStorageCheck<IdentityUser>>().Single();

        await check.ValidateAsync(TestContext.Current.CancellationToken);
        await hosted.StartAsync(TestContext.Current.CancellationToken);

        validations.Should().Be(1);
    }

    private static readonly string[] DistinctPrefixes = ["/Gateway", "/gateway"];
    private static readonly string[] CoalescedPrefix = ["/Gateway"];

    [Fact]
    public void Queue_Admission_Should_Validate_Required_Arguments_Before_Resolving_Services()
    {
        const string email = "recipient@example.test";
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        Action missingContext = () => IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(null!, email, endpoint);
        Action missingEndpoint = () => IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(new DefaultHttpContext(), email, null!);
        Action missingResetContext = () => IdentityEmailDelivery.QueuePasswordResetCode<IdentityUser>(null!, email);
        Action missingReserveContext = () => IdentityEmailDelivery.ReserveCallerAdmission(null!);
        Action missingRegistrationContext = () => IdentityEmailDelivery.ReserveRegistration(null!);

        missingContext.Should().Throw<ArgumentNullException>().WithParameterName("context");
        missingEndpoint.Should().Throw<ArgumentNullException>().WithParameterName("confirmationEndpoint");
        missingResetContext.Should().Throw<ArgumentNullException>().WithParameterName("context");
        missingReserveContext.Should().Throw<ArgumentNullException>().WithParameterName("context");
        missingRegistrationContext.Should().Throw<ArgumentNullException>().WithParameterName("context");
        IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(new DefaultHttpContext(), "not-an-email", endpoint)
            .Should().Be(IdentityEmailAdmission.InvalidEmail);
        IdentityEmailDelivery.QueuePasswordResetCode<IdentityUser>(new DefaultHttpContext(), "not-an-email").Should().Be(IdentityEmailAdmission.InvalidEmail);
    }

    [Theory]
    [DataInlineUnit(0L)]
    [DataInlineUnit(4294967295L)]
    public void Standalone_Resend_Queue_Should_Reject_Unsupported_Timeouts(long milliseconds)
    {
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        services.Configure<IdentityConfirmationOptions>(options => options.ResendDeliveryTimeout = TimeSpan.FromMilliseconds(milliseconds));
        using var provider = services.BuildServiceProvider();
        Action validate = () => _ = provider.GetRequiredService<IOptions<IdentityConfirmationOptions>>().Value;
        validate.Should().Throw<OptionsValidationException>();
    }

    [Theory]
    [DataInlineUnit((string?)null, true)]
    [DataInlineUnit("tenant", true)]
    [DataInlineUnit("", false)]
    [DataInlineUnit("   ", false)]
    [DataInlineUnit(" tenant ", false)]
    [DataInlineUnit("tenant\n", false)]
    public void Standalone_Resend_Queue_Should_Validate_Tenant_Route_Parameter(string? parameter, bool valid)
    {
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        services.Configure<IdentityConfirmationOptions>(options => options.ResendTenantRouteParameter = parameter);
        using var provider = services.BuildServiceProvider();
        Action validate = () => _ = provider.GetRequiredService<IOptions<IdentityConfirmationOptions>>().Value;
        if (valid)
            validate.Should().NotThrow();
        else
            validate.Should().Throw<OptionsValidationException>();
    }

    [Theory]
    [DataInlineUnit(" ")]
    [DataInlineUnit("Confirm\r\nmessage")]
    public async Task Confirmation_Startup_Check_Should_Reject_Invalid_Subjects_Without_A_Page(string subject)
    {
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterFallback(services);
        services.Configure<IdentityConfirmationOptions>(options => options.Subject = subject);
        using var provider = services.BuildServiceProvider();
        var check = provider.GetServices<IDrnStartupCheck>().OfType<IdentityConfirmationStartupCheck>().Single();
        Func<Task> validate = () => check.ValidateAsync();
        await validate.Should().ThrowAsync<OptionsValidationException>().WithMessage("*subject*");
    }

    [Theory]
    [DataInlineUnit(null, null, null, true)]
    [DataInlineUnit("/User/ConfirmationResult", "~/account/welcome", "~/account/error", true)]
    [DataInlineUnit("/ConfirmationResult", "~", "~", true)]
    [DataInlineUnit("User/ConfirmationResult", null, null, false)]
    [DataInlineUnit("/User/ConfirmationResult.cshtml", null, null, false)]
    [DataInlineUnit("/../ConfirmationResult", null, null, false)]
    [DataInlineUnit(null, "//example.com", null, false)]
    [DataInlineUnit(null, "~//example.com", null, false)]
    [DataInlineUnit(null, "https://example.com/welcome", null, false)]
    [DataInlineUnit(null, null, "//example.com", false)]
    [DataInlineUnit(null, null, "https://example.com/error", false)]
    public void Standalone_Confirmation_Should_Validate_Page_And_Redirects(
        string? resultPage, string? successUrl, string? failureUrl, bool valid)
    {
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterFallback(services);
        services.Configure<DrnPageOptions>(options =>
        {
            options.Confirmation.ResultPage = resultPage;
            options.Confirmation.SuccessRedirectUrl = successUrl;
            options.Confirmation.FailureRedirectUrl = failureUrl;
        });
        using var provider = services.BuildServiceProvider();
        Action validate = () => _ = provider.GetRequiredService<IOptions<DrnPageOptions>>().Value;
        if (valid)
            validate.Should().NotThrow();
        else
            validate.Should().Throw<OptionsValidationException>().WithMessage("*Confirmation.*");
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

    [Theory]
    [DataInlineUnit("application/json;q=0.9, text/html;q=0.9", true)]
    [DataInlineUnit("application/json;q=0.9, text/html;q=0.8", false)]
    [DataInlineUnit("text/html;q=0", false)]
    public async Task IdentityConfirmationViews_Should_Handle_Accept_TieBreaking_And_FailureRedirect_Headers(
        string acceptHeader, bool expectsBrowserView)
    {
        var services = new ServiceCollection();
        services.Configure<DrnPageOptions>(options => options.Confirmation.FailureRedirectUrl = "~/confirm-failed");
        services.AddTransient<IdentityConfirmationViews>();
        await using var provider = services.BuildServiceProvider();

        var http = new DefaultHttpContext { RequestServices = provider };
        http.Request.PathBase = "/app";
        http.Request.Headers.Accept = acceptHeader;

        var views = IdentityConfirmationViews.ForBrowser(http);
        (views != null).Should().Be(expectsBrowserView);
        if (views == null)
            return;

        var browserResult = await views.BrowserResultAsync(http, confirmed: false, changingEmail: false);
        var redirect = browserResult.Should().BeOfType<RedirectHttpResult>().Which;
        redirect.Url.Should().Be("/app/confirm-failed");
        http.Response.Headers.CacheControl.ToString().Should().Be("no-store");
        http.Response.Headers["Referrer-Policy"].ToString().Should().Be("no-referrer");

        var failureHttp = new DefaultHttpContext { RequestServices = provider };
        failureHttp.Request.PathBase = "/app";
        failureHttp.Request.Headers.Accept = acceptHeader;
        var failureResult = await views.RenderFailureResultAsync(failureHttp, StatusCodes.Status400BadRequest, changingEmail: false);
        failureResult.Should().BeOfType<LocalRedirectResult>().Which.Url.Should().Be("/app/confirm-failed");
        failureHttp.Response.Headers.CacheControl.ToString().Should().Be("no-store");
        failureHttp.Response.Headers["Referrer-Policy"].ToString().Should().Be("no-referrer");
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Disabled_Result_Page_Should_Keep_Only_The_Configured_Confirmation_Redirect(bool redirectSuccess)
    {
        var services = new ServiceCollection();
        services.Configure<DrnPageOptions>(options =>
        {
            options.Confirmation.ResultPage = null;
            if (redirectSuccess) options.Confirmation.SuccessRedirectUrl = "/confirmed";
            else options.Confirmation.FailureRedirectUrl = "/retry";
        });
        services.AddTransient<IdentityConfirmationViews>();
        using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        http.Request.PathBase = "/app";
        http.Request.Headers.Accept = "application/json";
        IdentityConfirmationViews.ForBrowser(http).Should().BeNull();
        http.Request.Headers.Accept = "text/html";
        var views = IdentityConfirmationViews.ForBrowser(http)!;

        (await views.BrowserResultAsync(http, !redirectSuccess, changingEmail: false)).Should().BeNull();
        var result = await views.BrowserResultAsync(http, redirectSuccess, changingEmail: false);
        result.Should().BeOfType<RedirectHttpResult>().Which.Url.Should().Be(redirectSuccess ? "/app/confirmed" : "/app/retry");
        http.Response.Headers.CacheControl.ToString().Should().Be("no-store");
        http.Response.Headers["Referrer-Policy"].ToString().Should().Be("no-referrer");
    }

    [Theory]
    [DataInlineUnit((string?)null, "~/confirmed", "none", true)]
    [DataInlineUnit("/User/ConfirmationResult", null, "none", false)]
    [DataInlineUnit("/User/ConfirmationResult", null, "unresolvable-pageutils", false)]
    [DataInlineUnit("/User/ConfirmationResult", null, "scoped", true)]
    public async Task Standalone_Resend_Queue_Should_Require_Resolvable_IPageUtils_At_Startup_Only_When_ResultPage_Is_Configured(
        string? resultPage, string? successRedirectUrl, string rendererMode, bool valid)
    {
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        IdentityEmailDelivery.RegisterResendQueue(services);
        services.Configure<DrnPageOptions>(options =>
        {
            options.Confirmation.ResultPage = resultPage;
            options.Confirmation.SuccessRedirectUrl = successRedirectUrl;
        });
        if (rendererMode == "unresolvable-pageutils")
            services.AddTransient<IPageUtils, PageUtils>();
        else if (rendererMode == "scoped")
            services.AddScoped(_ => Substitute.For<IPageUtils>());

        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = rendererMode != "unresolvable-pageutils" });
        var startupService = provider.GetServices<IHostedService>().OfType<IdentityConfirmationStartupCheck>().Single();
        var startupCheck = provider.GetServices<IDrnStartupCheck>().OfType<IdentityConfirmationStartupCheck>().Single();

        Func<Task> startHostedService = () => startupService.StartAsync(CancellationToken.None);
        Func<Task> runStartupCheck = () => startupCheck.ValidateAsync(CancellationToken.None);
        if (valid)
        {
            await startHostedService.Should().NotThrowAsync();
            await runStartupCheck.Should().NotThrowAsync();
        }
        else
        {
            var hostedFailure = await startHostedService.Should().ThrowAsync<ConfigurationException>()
                .WithMessage("*ResultPage*IPageUtils*");
            hostedFailure.Which.InnerException.Should().BeOfType<InvalidOperationException>();
            var checkFailure = await runStartupCheck.Should().ThrowAsync<ConfigurationException>()
                .WithMessage("*ResultPage*IPageUtils*");
            checkFailure.Which.InnerException.Should().BeOfType<InvalidOperationException>();
        }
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

    [Theory]
    [DataInlineUnit("tenant", "east", "west")]
    [DataInlineUnit(null, "?TENANT=east", "?TENANT=west")]
    public async Task Pending_Resends_Should_Coalesce_Within_The_Store_And_Share_One_Caller_Limit(
        string? tenantParameter, string east, string west)
    {
        var queue = new RegistrationEmailQueue(Options.Create(new IdentityConfirmationOptions { ResendTenantRouteParameter = tenantParameter }));
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        var http = new DefaultHttpContext();
        var log = Substitute.For<IScopedLog>();
        http.Features.Set(log);
        http.Request.Host = new HostString("example.test");
        http.Request.PathBase = "/gateway";
        http.Request.RouteValues["tenant"] = "east";
        http.Request.RouteValues["controller"] = "Register";
        http.Request.RouteValues["action"] = "ResendConfirmationEmail";
        const string email = "pending@example.test";
        log.CorrelationId.Returns("first-request");
        queue.TryEnqueue<IdentityUser>(http, email, endpoint).Should().BeTrue();
        log.CorrelationId.Returns("later-request");
        http.Request.RouteValues.Clear();
        http.Request.RouteValues["page"] = "/User/ResendConfirmationEmail";
        http.Request.RouteValues["tenant"] = "east";
        queue.TryEnqueue<IdentityUser>(http, email.ToUpperInvariant(), endpoint).Should().BeTrue();
        http.Request.RouteValues["tenant"] = "west";
        queue.TryEnqueue<IdentityUser>(http, email, endpoint).Should().BeTrue();
        queue.TryEnqueue<SampleUser>(http, email, endpoint).Should().BeTrue();
        foreach (var name in new[] { "four", "five", "suppressed" })
            queue.TryEnqueue<IdentityUser>(http, $"{name}@example.test", endpoint).Should().BeTrue();
        log.Received(1).Add("IdentityMailSuppressionReason", "CallerLimit");
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        queue.TryEnqueue<IdentityUser>(http, "other-caller@example.test", endpoint).Should().BeTrue();

        queue.Requests.Complete();
        var items = new List<(string?, string)>();
        await queue.Requests.RunAsync((request, _) =>
        {
            request.Diagnostics.OriginCorrelationId.Should().Be(items.Count == 0 ? "first-request" : "later-request");
            items.Add((request.Key.Tenant, request.Email));
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan);
        items.Should().Equal((east, email), (west, email), (west, email), (west, "four@example.test"),
            (west, "five@example.test"), (west, "other-caller@example.test"));
    }

    [Fact]
    public void Full_Queue_Should_Return_Capacity_Pressure_For_Duplicates_And_Missing_Tenants()
    {
        var queue = new RegistrationEmailQueue(Options.Create(new IdentityConfirmationOptions { ResendTenantRouteParameter = "tenant" }));
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        var http = new DefaultHttpContext();
        var log = Substitute.For<IScopedLog>();
        http.Features.Set(log);
        const string email = "pending@example.test";
        queue.TryEnqueue<IdentityUser>(http, email, endpoint).Should().BeTrue();
        log.Received(1).Add("IdentityMailSuppressionReason", "MissingTenant");
        for (var i = 1; i <= 128; i++)
        {
            http.Connection.RemoteIpAddress = System.Net.IPAddress.Parse($"192.0.2.{i}");
            http.Request.RouteValues["tenant"] = $"tenant-{i}";
            queue.TryEnqueue<IdentityUser>(http, email, endpoint).Should().BeTrue();
        }
        queue.TryEnqueue<IdentityUser>(http, email, endpoint).Should().BeFalse();
        http.Request.RouteValues.Clear();
        queue.TryEnqueue<IdentityUser>(http, email, endpoint).Should().BeFalse();
    }

    [Fact]
    public void Abandoned_Registration_Should_Release_Exactly_One_Slot()
    {
        var queue = new RegistrationEmailQueue();
        using var reservation = queue.ReserveRegistration(new DefaultHttpContext());
        var other = new DefaultHttpContext();
        for (var i = 1; i < 128; i++)
        {
            other.Connection.RemoteIpAddress = System.Net.IPAddress.Parse($"192.0.2.{i}");
            queue.TryEnqueue<IdentityUser>(other, $"pending-{i}@example.test", null).Should().BeTrue();
        }
        queue.TryEnqueue<IdentityUser>(other, "last@example.test", null).Should().BeFalse();
        reservation.Dispose();
        reservation.Dispose();
        queue.TryEnqueue<IdentityUser>(other, "last@example.test", null).Should().BeTrue();
        queue.ReserveCaller(other).Should().Be(IdentityEmailAdmission.QueueUnavailable);
    }

    [Fact]
    public async Task Registration_Should_Only_Reserve_Slots_Already_Returned_To_The_Work_Queue()
    {
        var queue = new RegistrationEmailQueue();
        var http = new DefaultHttpContext();
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        var capacity = queue.Requests.AvailableSlots;
        for (var i = 2; i < capacity; i++)
            queue.TryQueueInitialPasswordCode<IdentityUser>(http, $"pending-{i}@example.test").Should().BeTrue();

        var registration = new DefaultHttpContext();
        using var reservation = queue.ReserveRegistration(registration);
        reservation.Admission.Should().Be(IdentityEmailAdmission.Acknowledged);
        reservation.Suppressed.Should().BeFalse();
        var first = true;
        await queue.Requests.RunAsync((request, _) =>
        {
            if (!first) return Task.CompletedTask;
            first = false;
            // Model one occupied slot whose pending key has already been removed.
            queue.Requests.TryEnqueue(request).Should().BeTrue();
            using var blocked = queue.ReserveRegistration(http);
            blocked.Admission.Should().Be(IdentityEmailAdmission.QueueUnavailable);
            queue.TryEnqueue<IdentityUser>(registration, "reserved@example.test", endpoint).Should().BeTrue();
            queue.Requests.Complete();
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan, cancellationToken: TestContext.Current.CancellationToken);
        queue.Requests.AvailableSlots.Should().Be(capacity);
    }

    [Fact]
    public void Rejected_Direct_Enqueue_Should_Not_Consume_Caller_Quota()
    {
        var queue = new RegistrationEmailQueue();
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        var http = new DefaultHttpContext();
        var log = Substitute.For<IScopedLog>();
        http.Features.Set(log);
        queue.Requests.Complete();

        for (var i = 0; i < 6; i++)
            queue.TryEnqueue<IdentityUser>(http, $"rejected-{i}@example.test", endpoint).Should().BeFalse();

        log.DidNotReceive().Add("IdentityMailSuppressionReason", "CallerLimit");
    }

    [Fact]
    public void Recipient_Cooldown_Should_Outlive_1024_Other_Deliveries_Until_Expiry()
    {
        var clock = new DRN.Test.Utils.Testing.TestTimeProvider();
        var options = Options.Create(new IdentityConfirmationOptions { ResendTenantRouteParameter = "tenant" });
        var queue = new RegistrationEmailQueue(options, clock);
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        var http = new DefaultHttpContext();
        http.Request.PathBase = "/gateway";
        http.Request.RouteValues["tenant"] = "one";
        for (var i = 0; i <= 1024; i++)
            queue.MarkDelivered(new RegistrationEmailKey(typeof(IdentityUser), http.Request.Host, http.Request.PathBase.Value, "one", $"USER-{i}@EXAMPLE.TEST", false));

        const string email = "user-0@example.test";
        queue.TryEnqueue<IdentityUser>(http, email, endpoint, null, null, out var suppressed).Should().BeTrue();
        suppressed.Should().BeTrue();
        clock.Advance(TimeSpan.FromMinutes(1));
        queue.TryEnqueue<IdentityUser>(http, email, endpoint, null, null, out suppressed).Should().BeTrue();
        suppressed.Should().BeFalse();
    }

    [Fact]
    public void Initial_Password_Code_Should_Respect_Tenant_And_Recipient_Limits()
    {
        var options = Options.Create(new IdentityConfirmationOptions { ResendTenantRouteParameter = "tenant" });
        var queue = new RegistrationEmailQueue(options);
        var http = new DefaultHttpContext();
        const string email = "owner@example.test";
        var log = Substitute.For<IScopedLog>();
        http.Features.Set(log);
        var capacity = queue.Requests.AvailableSlots;
        queue.TryQueueInitialPasswordCode<IdentityUser>(http, email).Should().BeTrue();
        log.Received(1).Add("IdentityMailSuppressionReason", "MissingTenant");
        queue.Requests.AvailableSlots.Should().Be(capacity);
        http.Request.RouteValues["tenant"] = "one";
        queue.MarkDelivered(new RegistrationEmailKey(typeof(IdentityUser), http.Request.Host, http.Request.PathBase.Value, "one", email.ToUpperInvariant(), true));
        queue.TryQueueInitialPasswordCode<IdentityUser>(http, email).Should().BeTrue();
        log.Received(1).Add("IdentityMailSuppressionReason", "RecipientCooldown");
        queue.Requests.AvailableSlots.Should().Be(capacity);
        http.Request.RouteValues["tenant"] = "two";
        queue.TryQueueInitialPasswordCode<IdentityUser>(http, email).Should().BeTrue();
        queue.Requests.AvailableSlots.Should().Be(capacity - 1);
    }

    [Fact]
    public async Task Bounded_Caller_Tracking_Should_Preserve_Active_Limits_And_Bound_Overflow()
    {
        var clock = new DRN.Test.Utils.Testing.TestTimeProvider();
        var queue = new RegistrationEmailQueue(clock: clock);
        var http = new DefaultHttpContext();
        var log = Substitute.For<IScopedLog>();
        http.Features.Set(log);
        var first = System.Net.IPAddress.Parse("10.0.0.0");
        http.Connection.RemoteIpAddress = first;
        for (var i = 0; i < 5; i++)
        {
            using var reservation = queue.ReserveRegistration(http);
            reservation.Suppressed.Should().BeFalse();
        }
        for (var i = 1; i < 1024; i++)
        {
            http.Connection.RemoteIpAddress = System.Net.IPAddress.Parse($"10.0.{i / 256}.{i % 256}");
            queue.ReserveCaller(http).Should().Be(IdentityEmailAdmission.Acknowledged);
        }
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        queue.ReserveCaller(http).Should().Be(IdentityEmailAdmission.Acknowledged);
        queue.TryEnqueue<IdentityUser>(http, "pending@example.test", null).Should().BeTrue();
        http.Request.RouteValues["page"] = "/User/ForgotPassword";
        queue.TryEnqueue<IdentityUser>(http, "pending@example.test", null).Should().BeTrue();
        http.Request.RouteValues.Clear();
        for (var i = 1; i < 5; i++)
        {
            http.Connection.RemoteIpAddress = System.Net.IPAddress.Parse($"192.0.2.{i}");
            using var reservation = queue.ReserveRegistration(http);
            reservation.Suppressed.Should().BeFalse();
        }
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("192.0.2.5");
        using var overflow = queue.ReserveRegistration(http);
        overflow.Suppressed.Should().BeTrue();
        http.Connection.RemoteIpAddress = first;
        using var returning = queue.ReserveRegistration(http);
        returning.Suppressed.Should().BeTrue();
        log.Received(2).Add("IdentityMailSuppressionReason", "CallerLimit");

        clock.Advance(TimeSpan.FromMinutes(1));
        using var renewed = queue.ReserveRegistration(http);
        renewed.Suppressed.Should().BeFalse();
        var confirmation = new ApiEndpoint(typeof(object), "ConfirmEmail");
        http.Request.RouteValues["tenant"] = "east";
        http.Request.RouteValues["action"] = "confirm";
        queue.TryEnqueue<IdentityUser>(http, "pending@example.test", confirmation).Should().BeTrue();
        http.Request.RouteValues["action"] = "other";
        queue.TryEnqueue<IdentityUser>(http, "pending@example.test", confirmation).Should().BeTrue();
        queue.TryEnqueue<IdentityUser>(http, "pending@example.test", null).Should().BeTrue();
        http.Request.RouteValues["tenant"] = "west";
        queue.TryEnqueue<IdentityUser>(http, "pending@example.test", null).Should().BeTrue();

        queue.Requests.Complete();
        var keys = new List<RegistrationEmailKey>();
        await queue.Requests.RunAsync((request, _) => { keys.Add(request.Key); return Task.CompletedTask; }, Timeout.InfiniteTimeSpan);
        keys.Select(key => (key.Tenant, key.IsRecovery)).Should().Equal(
            (string.Empty, true), ("?TENANT=east", false), ("?TENANT=east", true), ("?TENANT=west", true));
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public async Task Prefix_Coalescing_Should_Respect_Deployment_Casing_And_Preserve_The_Original_Path(bool ignoreCase)
    {
        var queue = new RegistrationEmailQueue(Options.Create(new IdentityConfirmationOptions { IgnoreResendPathBaseCase = ignoreCase }));
        var http = new DefaultHttpContext();
        foreach (var prefix in DistinctPrefixes)
        {
            http.Request.PathBase = prefix;
            queue.TryEnqueue<IdentityUser>(http, "user@example.test", null).Should().BeTrue();
        }
        queue.Requests.Complete();
        var prefixes = new List<string?>();
        await queue.Requests.RunAsync((request, _) =>
        {
            prefixes.Add(request.PathBase.Value);
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan);
        prefixes.Should().Equal(ignoreCase ? CoalescedPrefix : DistinctPrefixes);
    }

    [Theory]
    [DataInlineUnit(true, "none")]
    [DataInlineUnit(false, "none")]
    [DataInlineUnit(false, "scoped")]
    [DataInlineUnit(false, "factory")]
    [DataInlineUnit(false, "warning")]
    [DataInlineUnit(false, "disposal")]
    [DataInlineUnit(false, "stalled-disposal")]
    public async Task Stalled_Resend_Should_Keep_Its_Scope_Without_Blocking_The_Queue_Or_Shutdown(bool stopDuringDelivery, string diagnosticFailure)
    {
        using var settings = diagnosticFailure == "scoped" ? SettingsProvider.Development() : null;
        var services = new ServiceCollection();
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        IdentityEmailDelivery.RegisterFallback<IdentityUser>(services);
        services.Configure<IdentityConfirmationOptions>(options =>
            options.ResendDeliveryTimeout = stopDuringDelivery ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(1));
        services.AddIdentityCore<IdentityUser>();
        var workerLog = new DeliveryTestLogger();
        var disposalStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDiagnostics = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeoutWarningScopes = 0;
        var loggerFactory = Substitute.For<ILoggerFactory>();
        loggerFactory.CreateLogger(Arg.Any<string>()).Returns(workerLog);
        services.AddSingleton(loggerFactory);
        if (diagnosticFailure == "scoped")
        {
            services.AddScoped<IScopedLog>(_ => new ScopedLog(settings!));
        }
        else if (diagnosticFailure != "none")
        {
            services.AddScoped<IScopedLog>(scope =>
            {
                var log = Substitute.For<IScopedLog, IAsyncDisposable>();
                if (scope.GetRequiredService<IHttpContextAccessor>().HttpContext != null) return log;
                if (diagnosticFailure == "factory") throw new InvalidOperationException("Diagnostics require a request.");
                if (diagnosticFailure == "disposal")
                {
                    log.ReturnsForAll<ValueTask>(_ => ValueTask.FromException(new InvalidOperationException("Diagnostics scope failed.")));
                    return log;
                }
                if (diagnosticFailure == "stalled-disposal")
                {
                    Interlocked.Increment(ref timeoutWarningScopes);
                    log.ReturnsForAll<ValueTask>(_ =>
                    {
                        disposalStarted.TrySetResult();
                        return new ValueTask(releaseDiagnostics.Task);
                    });
                    return log;
                }
                log.When(s => s.AddWarning(Arg.Any<string>(), Arg.Any<Exception?>()))
                    .Do(_ => throw new InvalidOperationException("Warning sink unavailable."));
                return log;
            });
        }
        const string email = "pending@example.test";
        var firstDisposed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        services.AddScoped<IUserStore<IdentityUser>>(scope =>
        {
            var store = Substitute.For<IUserEmailStore<IdentityUser>>();
            var user = new IdentityUser { Email = email };
            store.FindByEmailAsync(email.ToUpperInvariant(), Arg.Any<CancellationToken>()).Returns(user);
            store.GetEmailAsync(user, Arg.Any<CancellationToken>()).Returns(email);
            if (scope.GetRequiredService<IHttpContextAccessor>().HttpContext!.Request.Host.Host == "first.example.test")
                store.When(s => s.Dispose()).Do(_ => firstDisposed.TrySetResult());
            return store;
        });
        var first = new TaskCompletionSource<HttpContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var afterTimeouts = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = Substitute.For<IIdentityConfirmationService>();
        sender.SendConfirmationEmailAsync(Arg.Any<IdentityUser>(), Arg.Any<UserManager<IdentityUser>>(), Arg.Any<HttpContext>(), endpoint, email)
            .Returns(call =>
            {
                var http = call.Arg<HttpContext>();
                if (http.Request.Host.Host == "first.example.test")
                {
                    first.TrySetResult(http);
                    return release.Task;
                }
                if (http.Request.Host.Host == "another-timeout.example.test")
                    return Task.Delay(Timeout.Infinite, http.RequestAborted);
                if (http.Request.Host.Host == "after-timeouts.example.test") afterTimeouts.TrySetResult();
                second.TrySetResult();
                return Task.CompletedTask;
            });
        services.AddSingleton(sender);
        await using var provider = services.BuildServiceProvider();
        var worker = provider.GetServices<IHostedService>().OfType<RegistrationEmailWorker>().Single();
        var limit = TimeSpan.FromSeconds(10);
        using var shutdown = new CancellationTokenSource();
        await worker.StartAsync(CancellationToken.None);
        try
        {
            var http = new DefaultHttpContext { RequestServices = provider };
            var origin = Substitute.For<IScopedLog>();
            origin.CorrelationId.Returns("timeout-origin");
            http.Features.Set(origin);
            http.Request.Host = new HostString("first.example.test");
            IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, email, endpoint);
            var stalled = await first.Task.WaitAsync(limit);
            origin.CorrelationId.Returns("next-origin");
            if (!stopDuringDelivery)
            {
                http.Request.Host = new HostString("second.example.test");
                IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, email, endpoint);
                await second.Task.WaitAsync(limit);
                if (diagnosticFailure == "stalled-disposal")
                {
                    await disposalStarted.Task.WaitAsync(limit);
                    http.Request.Host = new HostString("another-timeout.example.test");
                    IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, email, endpoint);
                    http.Request.Host = new HostString("after-timeouts.example.test");
                    IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, email, endpoint);
                    await afterTimeouts.Task.WaitAsync(limit);
                    await worker.StopAsync(CancellationToken.None).WaitAsync(limit);
                    Volatile.Read(ref timeoutWarningScopes).Should().Be(1);
                    releaseDiagnostics.TrySetException(new InvalidOperationException("Diagnostic disposer failed."));
                }
                var warning = await workerLog.TimeoutWarning.Task.WaitAsync(limit);
                warning.Should().Contain("timeout-origin").And.NotContain("next-origin");
                if (diagnosticFailure == "scoped")
                    warning.Should().Contain(nameof(TimeoutException));
                else
                    warning.Should().StartWith("Queued email delivery timed out.");
            }
            var stopping = worker.StopAsync(shutdown.Token);
            if (stopDuringDelivery)
            {
                // The host gives active deliveries a chance to drain before cancelling.
                stopping.IsCompleted.Should().BeFalse();
                stalled.RequestAborted.IsCancellationRequested.Should().BeFalse();
                var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var registration = stalled.RequestAborted.Register(() => cancelled.TrySetResult());
                await shutdown.CancelAsync();
                await cancelled.Task.WaitAsync(limit);
            }
            await stopping.WaitAsync(limit);
            stalled.RequestAborted.IsCancellationRequested.Should().BeTrue();
            firstDisposed.Task.IsCompleted.Should().BeFalse();
            stalled.RequestServices.GetRequiredService<UserManager<IdentityUser>>().Should().NotBeNull();
        }
        finally
        {
            release.TrySetResult();
            releaseDiagnostics.TrySetResult();
            await worker.StopAsync(shutdown.Token).WaitAsync(limit);
        }
        await firstDisposed.Task.WaitAsync(limit);
    }

    [Fact]
    public async Task Standard_Host_Worker_Should_Resolve_Each_Store_With_Its_Origin_And_Continue_After_A_Delivery_Failure()
    {
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection().AddLogging();
        services.AddScoped<IScopedLog>(_ => new ScopedLog(settings));
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        IdentityEmailDelivery.RegisterFallback<IdentityUser>(services);
        services.AddIdentityCore<IdentityUser>();
        const string email = "pending@example.test";
        services.AddScoped<IUserStore<IdentityUser>>(scope =>
        {
            var origin = scope.GetRequiredService<IHttpContextAccessor>().HttpContext!.Request.Host.Host;
            var user = new IdentityUser { Id = origin, Email = email };
            var store = Substitute.For<IUserEmailStore<IdentityUser>>();
            store.FindByEmailAsync(email.ToUpperInvariant(), Arg.Any<CancellationToken>()).Returns(user);
            store.GetEmailAsync(user, Arg.Any<CancellationToken>()).Returns(email);
            return store;
        });
        var firstStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var capturedContexts = new List<ExecutionContext>();
        var deliveryLogs = new List<IReadOnlyDictionary<string, object>>();
        var confirmation = Substitute.For<IIdentityConfirmationService>();
        confirmation.SendConfirmationEmailAsync(Arg.Any<IdentityUser>(), Arg.Any<UserManager<IdentityUser>>(), Arg.Any<HttpContext>(), endpoint, email)
            .Returns(call =>
            {
                var user = call.Arg<IdentityUser>();
                capturedContexts.Add(ExecutionContext.Capture()!);
                deliveryLogs.Add(call.Arg<HttpContext>().Features.Get<IScopedLog>()!.GetLogs());
                if (user.Id == "first.example.test")
                {
                    firstStarted.SetResult(call.Arg<HttpContext>().RequestAborted);
                    return firstDelivery.Task;
                }
                received.TrySetResult(user.Id);
                return Task.CompletedTask;
            });
        services.AddSingleton(confirmation);
        await using var provider = services.BuildServiceProvider();

        var worker = provider.GetServices<IHostedService>().OfType<RegistrationEmailWorker>().Single();
        await worker.StartAsync(CancellationToken.None);
        try
        {
            var http = new DefaultHttpContext { RequestServices = provider };
            var originLog = new ScopedLog(settings);
            http.Features.Set<IScopedLog>(originLog);
            foreach (var host in new[] { "first.example.test", "second.example.test" })
            {
                http.Request.Host = new HostString(host);
                IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, email, endpoint)
                    .Should().Be(IdentityEmailAdmission.Acknowledged);
                http.Features.Set<IScopedLog>(null);
            }
            var limit = TimeSpan.FromSeconds(10);
            var active = await firstStarted.Task.WaitAsync(limit);
            var stopping = worker.StopAsync(CancellationToken.None);
            stopping.IsCompleted.Should().BeFalse();
            active.IsCancellationRequested.Should().BeFalse();
            IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, "late@example.test", endpoint)
                .Should().Be(IdentityEmailAdmission.QueueUnavailable);
            firstDelivery.SetException(new SmtpDeliveryException(SmtpDeliveryStage.Send));
            (await received.Task.WaitAsync(limit)).Should().Be("second.example.test");
            await stopping.WaitAsync(limit);
            worker.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue();
            active.IsCancellationRequested.Should().BeFalse();
            var accessor = provider.GetRequiredService<IHttpContextAccessor>();
            capturedContexts.Should().HaveCount(2);
            deliveryLogs[0]["OriginCorrelationId"].Should().Be(originLog.CorrelationId);
            deliveryLogs[0]["CorrelationId"].Should().NotBe(originLog.CorrelationId);
            deliveryLogs[1].Should().NotContainKey("OriginCorrelationId");
            foreach (var captured in capturedContexts)
                ExecutionContext.Run(captured, _ => accessor.HttpContext.Should().BeNull(), null);
            await confirmation.Received(1).SendConfirmationEmailAsync(Arg.Is<IdentityUser>(user => user.Id == "first.example.test"),
                Arg.Any<UserManager<IdentityUser>>(), Arg.Any<HttpContext>(), endpoint, email);
        }
        finally
        {
            firstDelivery.TrySetResult();
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Theory]
    [DataInlineUnit("account-42", false, true)]
    [DataInlineUnit("184297", true, true)]
    [DataInlineUnit("+12025550123", false, true)]
    [DataInlineUnit("202-555-0123", true, true)]
    [DataInlineUnit("private-id@example.test", false, false)]
    [DataInlineUnit("private-id@example.test", true, false)]
    public async Task Change_Delivery_Warnings_Should_Trace_The_Origin_And_Preserve_Non_Email_Ids(
        string id, bool scoped, bool expectId)
    {
        using var settings = SettingsProvider.Development();
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        if (scoped) services.AddScoped<IScopedLog>(_ => new ScopedLog(settings));
        var logger = new DeliveryTestLogger();
        var factory = Substitute.For<ILoggerFactory>();
        factory.CreateLogger(Arg.Any<string>()).Returns(logger);
        services.AddSingleton(factory);
        await using var provider = services.BuildServiceProvider();
        var queue = provider.GetRequiredService<RegistrationEmailQueue>();
        var http = new DefaultHttpContext();
        var origin = Substitute.For<IScopedLog>();
        origin.CorrelationId.Returns("change-origin");
        http.Features.Set(origin);
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        queue.TryEnqueue<IdentityUser>(http, "private@example.test", endpoint, id, "stamp-probe", out _)
            .Should().BeTrue();
        queue.Requests.Complete();

        // Missing UserManager triggers a delivery warning without an SMTP connection.
        var worker = provider.GetServices<IHostedService>().OfType<RegistrationEmailWorker>().Single();
        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        var warning = logger.Messages.Should().ContainSingle().Which;
        warning.Should().NotContain("private@example.test").And.NotContain("stamp-probe");
        if (!expectId) warning.Should().NotContain(id);
        if (!scoped)
        {
            warning.Should().Contain("OriginCorrelationId=change-origin");
            if (expectId) warning.Should().Contain($"ChangeUserId={id}");
            return;
        }

        var fields = JsonSerializer.Deserialize<JsonElement>(warning);
        fields.GetProperty("OriginCorrelationId").GetString().Should().Be("change-origin");
        fields.GetProperty("CorrelationId").GetString().Should().NotBeNullOrWhiteSpace().And.NotBe("change-origin");
        if (expectId) fields.GetProperty("ChangeUserId").GetString().Should().Be(id);
        else fields.TryGetProperty("ChangeUserId", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Email_Based_Ids_Should_Still_Select_The_Account_And_Coalesce_Only_Matching_Requests()
    {
        const string firstId = "first@example.test";
        const string secondId = "second@example.test";
        var services = new ServiceCollection();
        IdentityEmailDelivery.RegisterResendQueue(services);
        services.AddIdentityCore<IdentityUser>();
        var store = Substitute.For<IUserStore<IdentityUser>>();
        store.FindByIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((IdentityUser?)null);
        services.AddSingleton(store);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var queue = provider.GetRequiredService<RegistrationEmailQueue>();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        foreach (var id in new[] { firstId, firstId, secondId })
            queue.TryEnqueue<IdentityUser>(http, "new@example.test", endpoint, id, "stamp", out _).Should().BeTrue();
        queue.Requests.Complete();

        await queue.Requests.RunAsync(async (request, _) =>
        {
            request.Diagnostics.ChangeUserId.Should().BeNull();
            request.Key.ChangeUserId.Should().BeNull();
            await request.DeliverAsync(http);
        }, Timeout.InfiniteTimeSpan);

        await store.Received(1).FindByIdAsync(firstId, Arg.Any<CancellationToken>());
        await store.Received(1).FindByIdAsync(secondId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Worker_Should_Continue_After_Async_Disposal_And_Logger_Failure()
    {
        var services = new ServiceCollection();
        var endpoint = new ApiEndpoint(typeof(object), "ConfirmEmail");
        IdentityEmailDelivery.RegisterFallback<IdentityUser>(services);
        services.AddIdentityCore<IdentityUser>();
        var workerLog = new DeliveryTestLogger(failFirst: true);
        var loggerFactory = Substitute.For<ILoggerFactory>();
        loggerFactory.CreateLogger(Arg.Any<string>()).Returns(workerLog);
        services.AddSingleton(loggerFactory);
        const string email = "pending@example.test";
        services.AddScoped<IUserStore<IdentityUser>>(scope =>
        {
            var origin = scope.GetRequiredService<IHttpContextAccessor>().HttpContext!.Request.Host.Host;
            var user = new IdentityUser { Id = origin, Email = email };
            var store = Substitute.For<IUserEmailStore<IdentityUser>>();
            store.FindByEmailAsync(email.ToUpperInvariant(), Arg.Any<CancellationToken>()).Returns(user);
            store.GetEmailAsync(user, Arg.Any<CancellationToken>()).Returns(email);
            return store;
        });
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstAttempts = 0;
        var retried = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposalHosts = new ConcurrentQueue<string?>();
        var disposalContexts = new ConcurrentQueue<ExecutionContext>();
        services.AddScoped<IIdentityConfirmationService>(scope =>
        {
            var confirmation = Substitute.For<IIdentityConfirmationService, IAsyncDisposable>();
            var accessor = scope.GetRequiredService<IHttpContextAccessor>();
            var host = accessor.HttpContext!.Request.Host.Host;
            confirmation.ReturnsForAll<ValueTask>(_ =>
            {
                disposalHosts.Enqueue(accessor.HttpContext?.Request.Host.Host);
                disposalContexts.Enqueue(ExecutionContext.Capture()!);
                return host == "first.example.test" ? ValueTask.FromException(new InvalidOperationException(email)) : ValueTask.CompletedTask;
            });
            confirmation.SendConfirmationEmailAsync(Arg.Any<IdentityUser>(), Arg.Any<UserManager<IdentityUser>>(), Arg.Any<HttpContext>(), endpoint, email)
                .Returns(call =>
                {
                    var user = call.Arg<IdentityUser>();
                    if (user.Id == "first.example.test")
                    {
                        if (Interlocked.Increment(ref firstAttempts) == 2) retried.SetResult();
                        return Task.FromException(new SmtpDeliveryException(SmtpDeliveryStage.Send));
                    }
                    received.TrySetResult(user.Id);
                    return Task.CompletedTask;
                });
            return confirmation;
        });
        await using var provider = services.BuildServiceProvider();

        var worker = provider.GetServices<IHostedService>().OfType<RegistrationEmailWorker>().Single();
        await worker.StartAsync(CancellationToken.None);
        try
        {
            var http = new DefaultHttpContext { RequestServices = provider };
            foreach (var host in new[] { "first.example.test", "second.example.test" })
            {
                http.Request.Host = new HostString(host);
                IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, email, endpoint);
            }
            (await received.Task.WaitAsync(TimeSpan.FromSeconds(10))).Should().Be("second.example.test");
            workerLog.Messages.Should().ContainSingle(message => message == "The queued email could not be processed.");
            workerLog.Messages.Should().NotContain(message => message != null && message.Contains(email));
            http.Request.Host = new HostString("first.example.test");
            IdentityEmailDelivery.QueueRegistrationInstructions<IdentityUser>(http, email, endpoint);
            await retried.Task.WaitAsync(TimeSpan.FromSeconds(10));
            provider.GetRequiredService<RegistrationEmailQueue>().Requests.Complete();
            await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
            disposalHosts.Should().Equal("first.example.test", "second.example.test", "first.example.test");
            var accessor = provider.GetRequiredService<IHttpContextAccessor>();
            foreach (var captured in disposalContexts)
                ExecutionContext.Run(captured, _ => accessor.HttpContext.Should().BeNull(), null);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private sealed class DeliveryTestLogger(bool failFirst = false) : ILogger
    {
        private int _calls;
        public ConcurrentQueue<string> Messages { get; } = new();
        public TaskCompletionSource<string> TimeoutWarning { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (failFirst && Interlocked.Increment(ref _calls) == 1)
                throw new InvalidOperationException("Logger sink unavailable.");
            var message = formatter(state, exception);
            Messages.Enqueue(message);
            if (message.Contains("Queued email delivery timed out."))
                TimeoutWarning.TrySetResult(message);
        }
    }
}
