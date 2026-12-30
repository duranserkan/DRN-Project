using System.Xml.Linq;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Identity.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.WebUtilities;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class IdentitySmtpDeliveryTests
{
    [Theory]
    [DataInline]
    public async Task Identity_Mail_Should_Deliver_Multipart_Actions_And_Only_A_Protected_Reset_Ticket(DrnTestContext context)
    {
        const string confirmationUrl = "https://identity.example/verify?userId=fixture&code=confirmation";
        const string resetCode = "fixture-reset-code";
        const string approvalCode = "0123456789ABCDEF0123456789ABCDEF";
        var cancellationToken = TestContext.Current.CancellationToken;
        var inbox = await context.ContainerContext.Mailpit.StartAsync(cancellationToken: cancellationToken);
        var application = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<SampleProgram>();
        using var scope = application.Services.CreateScope();
        var services = scope.ServiceProvider;
        var sender = services.GetRequiredService<IEmailSender<IdentityUser>>();
        var accessor = services.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        var user = new IdentityUser { Email = email };
        try
        {
            // The registered sender builds its reset link from the request and the mapped Razor page.
            accessor.HttpContext = new DefaultHttpContext
            {
                RequestServices = services, RequestAborted = cancellationToken,
                Request = { Scheme = "https", Host = new HostString("identity.example") }
            };
            await sender.SendConfirmationLinkAsync(user, email, WebUtility.HtmlEncode(confirmationUrl));
            await sender.SendPasswordResetCodeAsync(user, email, resetCode);
            await AuthenticatorRecovery<IdentityUser>.SendApprovalAsync(services.GetRequiredService<IEmailSender>(), email, approvalCode);
            RegistrationEmailQueue.NotifyFactorChange<IdentityUser>(accessor.HttpContext, "42", email, "Authenticator replaced");
        }
        finally
        {
            accessor.HttpContext = previous;
        }

        var timeout = TimeSpan.FromSeconds(10);
        var reset = await inbox.WaitForMessageAsync(message => message.Subject == "Set or reset your password", timeout, cancellationToken);
        var registration = await inbox.WaitForMessageAsync(message => message.Subject == "Confirm your email address for Sample", timeout, cancellationToken);
        var approval = await inbox.WaitForMessageAsync(message => message.Subject == "Replace your authenticator", timeout, cancellationToken);
        var notice = await inbox.WaitForMessageAsync(message => message.Subject == "Authenticator replaced", timeout, cancellationToken);
        foreach (var summary in new[] { registration, reset, approval, notice })
        {
            (summary.From?.Address).Should().Be("noreply@localhost");
            summary.To.Single().Address.Should().Be(email);
        }

        var replacement = await inbox.GetMessageAsync(approval.Id, cancellationToken);
        replacement.Html.Should().Contain($"<code>{approvalCode}</code>");
        replacement.Text.Should().Contain(approvalCode).And.Contain("10 minutes");
        var alert = await inbox.GetMessageAsync(notice.Id, cancellationToken);
        alert.Html.Should().Contain("contact support immediately");
        alert.Text.Should().Contain("contact support immediately");

        var confirmation = await inbox.GetMessageAsync(registration.Id, cancellationToken);
        var action = XElement.Parse(confirmation.Html).Descendants("a").Single();
        action.Value.Should().Be("Confirm your email address");
        action.Attribute("href")!.Value.Should().Be(confirmationUrl);
        confirmation.Text.Should().Contain(confirmationUrl);

        var password = await inbox.GetMessageAsync(reset.Id, cancellationToken);
        var body = XElement.Parse(password.Html);
        body.Descendants("pre").Should().BeEmpty();
        var button = body.Descendants("a").Single();
        button.Value.Should().Be("Set a new password");
        var link = new Uri(button.Attribute("href")!.Value);
        var query = QueryHelpers.ParseQuery(link.Query);
        query.Keys.Should().Equal("ticket");
        var ticket = PasswordResetLink.ReadTicket<IdentityUser>(services, query["ticket"].Single());
        ticket.Should().NotBeNull();
        ticket!.Email.Should().Be(email);
        ticket.Code.Should().Be(resetCode);
        password.Html.Contains(resetCode, StringComparison.Ordinal).Should().BeFalse();
        password.Text.Contains(resetCode, StringComparison.Ordinal).Should().BeFalse();
        password.Text.Contains(link.AbsoluteUri, StringComparison.Ordinal).Should().BeTrue();
        await inbox.ClearAsync(cancellationToken);
        (await inbox.GetMessagesAsync(cancellationToken: cancellationToken)).Should().BeEmpty();
    }
}
