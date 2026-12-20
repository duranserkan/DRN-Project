using System.Net.Http.Json;
using System.Xml.Linq;
using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Test.Integration.Tests.Sample.Controller.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class MailpitIdentityDeliveryTests
{
    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task Registered_User_Should_Confirm_Delivered_Link_And_Sign_In_With_Mfa(DrnTestContext context, bool redirectOnSuccess)
    {
        context.AddToConfiguration("AllowedHosts", "identity.example");
        var inbox = await context.ContainerContext.Mailpit.StartAsync();
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            if (redirectOnSuccess)
                services.Configure<DrnPageOptions>(options => options.Confirmation.SuccessRedirectUrl = Get.Page.User.Login);
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { BaseAddress = new Uri("https://identity.example:8443"), AllowAutoRedirect = false });
        var credentials = CredentialsProvider.GenerateCredentials();
        var identity = Get.Endpoint.User.Identity;
        using var registration = await client.PostAsJsonAsync(identity.RegisterController.Register.RoutePattern!,
            new RegisterEmailRequest { Email = credentials.EmailAddress });
        registration.StatusCode.Should().Be(HttpStatusCode.OK);

        var loginUrl = identity.LoginController.Login.RoutePattern!;
        var login = new LoginRequest { Email = credentials.EmailAddress, Password = credentials.Password };
        using var unconfirmed = await client.PostAsJsonAsync(loginUrl, login);
        unconfirmed.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var summary = await AuthenticationHelper.WaitForRegistrationEmailAsync(inbox, credentials.EmailAddress);
        (summary.From?.Address).Should().Be("noreply@localhost");
        summary.Subject.Should().Be("Confirm your email address for Sample");
        summary.To.Single().Address.Should().Be(credentials.EmailAddress);
        var message = await inbox.GetMessageAsync(summary.Id);
        var body = XElement.Parse($"<body>{message.Html}</body>");
        var confirmButton = body.Descendants("a").Single();
        confirmButton.Value.Should().Be("Confirm your email address");
        var link = new Uri(confirmButton.Attribute("href")!.Value);
        link.GetLeftPart(UriPartial.Authority).Should().Be(client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        link.AbsolutePath.Should().Be(Get.Page.User.ConfirmEmail);
        using var preview = await client.GetAsync(link.PathAndQuery);
        preview.StatusCode.Should().Be(HttpStatusCode.OK);
        preview.Headers.CacheControl!.NoStore.Should().BeTrue();
        preview.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
        var html = await preview.Content.ReadAsStringAsync();
        html.Contains("<script", StringComparison.OrdinalIgnoreCase).Should().BeFalse();
        var form = PageTestHelper.ReadConfirmationForm(html);
        form.Attribute("method")!.Value.Should().Be("post");
        form.Attribute("action")!.Value.Should().Be(Get.Page.User.ConfirmEmail);
        var unverified = form.Descendants("input").Where(input => input.Attribute("name")!.Value is "userId" or "code")
            .ToDictionary(input => input.Attribute("name")!.Value, input => input.Attribute("value")!.Value);
        using var missingProof = await client.PostAsync(link.AbsolutePath, new FormUrlEncodedContent(unverified));
        missingProof.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var confirmed = await PageTestHelper.ConfirmEmailAsync(client, link.PathAndQuery, browser: true);
        confirmed.Headers.CacheControl!.NoStore.Should().BeTrue();
        confirmed.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
        if (redirectOnSuccess)
        {
            confirmed.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            confirmed.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Login);
        }
        else
        {
            confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
            confirmed.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
            (await confirmed.Content.ReadAsStringAsync()).Should().Contain("Email confirmed")
                .And.Contain($"href=\"{Get.Page.User.ForgotPassword}\"")
                .And.Contain($"href=\"{Get.Page.User.Login}\"").And.Contain("Skip to message")
                .And.NotContain("Resend confirmation email");
        }

        using var beforeReset = await client.PostAsJsonAsync(loginUrl, login);
        beforeReset.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var resetSummary = await inbox.WaitForMessageAsync(item => item.Subject == "Set or reset your password" &&
            item.To.Any(recipient => recipient.Address == credentials.EmailAddress), TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var resetMessage = await inbox.GetMessageAsync(resetSummary.Id);
        var resetBody = XElement.Parse($"<body>{resetMessage.Html}</body>");
        var resetButton = resetBody.Descendants("a").Single();
        resetButton.Value.Should().Be("Set a new password");
        var resetUrl = new Uri(resetButton.Attribute("href")!.Value);
        resetUrl.GetLeftPart(UriPartial.Authority).Should().Be(client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        resetUrl.AbsolutePath.Should().Be(Get.Page.User.ResetPassword);
        resetUrl.Query.StartsWith("?ticket=", StringComparison.Ordinal).Should().BeTrue();
        resetUrl.Query.Contains('&').Should().BeFalse();
        resetBody.Descendants("pre").Should().BeEmpty();
        resetMessage.Text.Contains(resetUrl.AbsoluteUri, StringComparison.Ordinal).Should().BeTrue();
        await AuthenticationHelper.SetPasswordFromInboxAsync(client, inbox, identity.PasswordController.Reset.RoutePattern!, credentials);
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var user = (await users.FindByEmailAsync(credentials.EmailAddress))!;
        (await users.IsEmailConfirmedAsync(user)).Should().BeTrue();
        (await users.ResetAuthenticatorKeyAsync(user)).Succeeded.Should().BeTrue();
        (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded.Should().BeTrue();
        var key = (await users.GetAuthenticatorKeyAsync(user))!;
        using var signedIn = await client.PostAsJsonAsync(loginUrl, new LoginRequest
        {
            Email = credentials.EmailAddress,
            Password = credentials.Password,
            TwoFactorCode = TotpUtils.GenerateTotpCode(key)
        });
        signedIn.StatusCode.Should().Be(HttpStatusCode.OK);
        await inbox.ClearAsync();
        (await inbox.GetMessagesAsync()).Should().BeEmpty();
    }
}
