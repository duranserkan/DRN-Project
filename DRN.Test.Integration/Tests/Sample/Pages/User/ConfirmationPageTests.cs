using System.Text;
using DRN.Framework.Hosting;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Sample.Pages.User;

public class ConfirmationPageTests
{
    [Theory]
    [DataInline]
    public async Task Expired_Registration_Links_Should_Lead_To_A_Resend_Form_For_Unconfirmed_Accounts(DrnTestContext context)
    {
        const string pathBase = "/gateway";
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        var confirmPath = pathBase + Get.Page.User.ConfirmEmail;
        string? deliveredLink = null;
        sender.SendConfirmationLinkAsync(Arg.Any<SampleUser>(), email, Arg.Do<string>(url => deliveredLink = url))
            .Returns(Task.CompletedTask);
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            PageTestHelper.AddStubEmailSender(services, sender);
            services.AddSingleton<IStartupFilter>(new PathBaseStartupFilter(pathBase));
            services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = TimeSpan.Zero);
        }));
        string authority;
        await using (application)
        {
            await context.ContainerContext.BindExternalDependenciesAsync();
            application.Server.PreserveExecutionContext = true;
            using var client = application.CreateClient(new() { AllowAutoRedirect = false });
            authority = client.BaseAddress!.GetLeftPart(UriPartial.Authority);
            client.DefaultRequestHeaders.Accept.ParseAdd("text/html");
            using var scope = application.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var pending = new SampleUser { Email = email, UserName = email };
            (await users.CreateAsync(pending)).Succeeded.Should().BeTrue();
            var confirmed = CredentialsProvider.GenerateCredentials().EmailAddress;
            await PageTestHelper.CreateConfirmedUserAsync(users, confirmed, CredentialsProvider.GenerateCredentials().Password);

            var token = await users.GenerateEmailConfirmationTokenAsync(pending);
            var code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
            using var expired = await PageTestHelper.ConfirmEmailAsync(client, $"{confirmPath}?userId={pending.Id}&code={code}", browser: true);
            expired.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            var resendPath = pathBase + Get.Page.User.ResendConfirmationEmail;
            var cancellationToken = TestContext.Current.CancellationToken;
            (await expired.Content.ReadAsStringAsync(cancellationToken)).Should().Contain($"href=\"{resendPath}\"");

            using var missingToken = new FormUrlEncodedContent(new Dictionary<string, string> { ["Email"] = email });
            using var rejected = await client.PostAsync(resendPath, missingToken, cancellationToken);
            rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using var invalid = await PageTestHelper.PostFormAsync(client, resendPath, new() { ["Email"] = "invalid-address" });
            invalid.StatusCode.Should().Be(HttpStatusCode.OK);
            (await invalid.Content.ReadAsStringAsync(cancellationToken)).Should().Contain("Enter a valid email address.");

            foreach (var address in new[] { confirmed, $"missing-{Guid.NewGuid():N}@example.com", email })
            {
                using var submitted = await PageTestHelper.PostFormAsync(client, resendPath, new() { ["Email"] = address });
                submitted.StatusCode.Should().Be(HttpStatusCode.SeeOther);
                submitted.Headers.Location!.OriginalString.Should().Be(resendPath);
                using var receipt = await client.GetAsync(resendPath, cancellationToken);
                (await receipt.Content.ReadAsStringAsync(cancellationToken)).Should().Contain("If this address belongs to an account that still needs confirmation")
                    .And.NotContain(address);
            }
        }
        await sender.Received(1).SendConfirmationLinkAsync(Arg.Any<SampleUser>(), email, Arg.Any<string>());
        var link = new Uri(WebUtility.HtmlDecode(deliveredLink!));
        link.GetLeftPart(UriPartial.Authority).Should().Be(authority);
        link.AbsolutePath.Should().Be(confirmPath);
        await sender.DidNotReceive().SendConfirmationLinkAsync(Arg.Any<SampleUser>(), Arg.Is<string>(address => address != email), Arg.Any<string>());
        await sender.DidNotReceiveWithAnyArgs().SendPasswordResetCodeAsync(default!, default!, default!);
    }

    [Theory]
    [DataInline]
    public async Task Resend_And_Forgot_Password_Should_Send_One_Setup_Link_For_A_Confirmed_Passwordless_Account(DrnTestContext context)
    {
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        var setup = PageTestHelper.CaptureResetCode(sender, email);
        var cancellationToken = TestContext.Current.CancellationToken;
        await using (var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
                         PageTestHelper.AddStubEmailSender(services, sender))))
        {
            await context.ContainerContext.BindExternalDependenciesAsync();
            using var client = application.CreateClient(new() { AllowAutoRedirect = false });
            using var scope = application.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            (await users.CreateAsync(new SampleUser { Email = email, UserName = email, EmailConfirmed = true })).Succeeded.Should().BeTrue();
            var resend = Get.Page.User.ResendConfirmationEmail;
            using var submitted = await PageTestHelper.PostFormAsync(client, resend, new() { ["Email"] = email.ToUpperInvariant() });
            submitted.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            submitted.Headers.Location!.OriginalString.Should().Be(resend);
            (await client.GetStringAsync(resend, cancellationToken)).Should().Contain("password setup link").And.NotContain(email);
            await setup.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

            var forgot = Get.Page.User.ForgotPassword;
            using var recovery = await PageTestHelper.PostFormAsync(client, forgot, new() { ["Email"] = email });
            recovery.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            recovery.Headers.Location!.OriginalString.Should().Be(forgot);
        }
        await sender.ReceivedWithAnyArgs(1).SendPasswordResetCodeAsync(default!, default!, default!);
        await sender.DidNotReceiveWithAnyArgs().SendConfirmationLinkAsync(default!, default!, default!);
    }

    [Theory]
    [DataInline(true)]
    [DataInline(false)]
    public async Task Invalid_Confirmation_Links_Should_Offer_Browser_Recovery_When_Configured(DrnTestContext context, bool customResultPage)
    {
        const string pathBase = "/gateway";
        var signInPath = Get.Page.User.Login;
        var resendPath = Get.Page.User.ResendConfirmationEmail;
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<IStartupFilter>(new PathBaseStartupFilter(pathBase));
            if (!customResultPage)
                services.PostConfigure<DrnPageOptions>(options => options.Confirmation.ResultPage = null);
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        var route = pathBase + "/" + Get.Endpoint.User.Identity.RegisterController.ConfirmEmail.RoutePattern!.TrimStart('/');
        var unknownUser = Guid.NewGuid().ToString();
        var cancellationToken = TestContext.Current.CancellationToken;
        if (!customResultPage)
        {
            var link = $"{pathBase}{Get.Page.User.ConfirmEmail}?userId={unknownUser}&code=unused-code";
            using var registration = await PageTestHelper.ConfirmEmailAsync(client, link, browser: true);
            registration.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await registration.Content.ReadAsStringAsync(cancellationToken)).Should().Contain("Request another confirmation email.")
                .And.NotContain("unused-code");

            using var change = await PageTestHelper.ConfirmEmailAsync(client, link + "&changedEmail=probe%40example.com", browser: true);
            change.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await change.Content.ReadAsStringAsync(cancellationToken)).Should().Contain("request the email change again.")
                .And.NotContain("Request another confirmation email.").And.NotContain("unused-code").And.NotContain("probe@example.com");
            return;
        }

        var resendLink = $"href=\"{pathBase}{resendPath}\"";
        foreach (var (query, status, registration) in new[]
                 {
                     ("?code=unused-code", HttpStatusCode.BadRequest, true),
                     ($"?userId={unknownUser}&code=unused-code", HttpStatusCode.Unauthorized, true),
                     ("?code=unused-code&changedEmail=", HttpStatusCode.BadRequest, false),
                     ($"?userId={unknownUser}&code=unused-code&changedEmail=", HttpStatusCode.Unauthorized, false),
                     ($"?userId={unknownUser}&code=unused-code&changedEmail=probe%40example.com", HttpStatusCode.Unauthorized, false)
                 })
        {
            using var response = await PageTestHelper.ConfirmEmailAsync(client, route + query, browser: true);
            response.StatusCode.Should().Be(status);
            response.Headers.CacheControl!.NoStore.Should().BeTrue();
            response.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
            response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
            var html = await response.Content.ReadAsStringAsync(cancellationToken);
            html.Should().Contain($"href=\"{pathBase}{signInPath}\"")
                .And.NotContain("unused-code").And.NotContain("probe@example.com");
            if (registration)
                html.Should().Contain(resendLink).And.Contain("Resend confirmation email");
            else
                html.Should().NotContain(resendLink).And.Contain("request the email change again.");
        }
    }

    [Theory]
    [DataInline]
    public async Task Rejected_Email_Change_Forms_Should_Offer_The_Account_Recovery_Path(DrnTestContext context)
    {
        var application = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<SampleProgram>();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");
        var cancellationToken = TestContext.Current.CancellationToken;
        await PageTestHelper.GetAntiforgeryTokenAsync(client, Get.Page.User.Login);
        foreach (var route in new[] { Get.Page.User.ConfirmEmail, Get.Endpoint.User.Identity.RegisterController.ConfirmEmail.RoutePattern! })
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["userId"] = Guid.NewGuid().ToString(), ["code"] = "unused-code", ["changedEmail"] = "probe@example.com"
            });
            using var response = await client.PostAsync(route, form, cancellationToken);
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await response.Content.ReadAsStringAsync(cancellationToken)).Should().Contain("request the email change again.");
        }
    }
}
