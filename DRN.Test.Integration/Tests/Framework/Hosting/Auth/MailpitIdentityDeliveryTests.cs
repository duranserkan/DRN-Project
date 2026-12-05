using System.Net.Http.Json;
using System.Xml.Linq;
using DRN.Framework.Utils.Auth.MFA;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class MailpitIdentityDeliveryTests
{
    [Theory]
    [DataInline]
    public async Task Registered_User_Should_Confirm_Delivered_Link_And_Sign_In_With_Mfa(DrnTestContext context)
    {
        context.AddToConfiguration("AllowedHosts", "identity.example");
        var inbox = await context.ContainerContext.Mailpit.StartAsync();
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder =>
            builder.ConfigureServices(services => services.PostConfigure<IdentityOptions>(options =>
            {
                options.SignIn.RequireConfirmedEmail = true;
                options.SignIn.RequireConfirmedPhoneNumber = false;
            })));
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { BaseAddress = new Uri("https://identity.example:8443"), AllowAutoRedirect = false });
        var credentials = CredentialsProvider.GenerateCredentials();
        var identity = Get.Endpoint.User.Identity;
        using var registration = await client.PostAsJsonAsync(identity.RegisterController.Register.RoutePattern!,
            new RegisterRequest { Email = credentials.EmailAddress, Password = credentials.Password });
        registration.StatusCode.Should().Be(HttpStatusCode.OK);

        var loginUrl = identity.LoginController.Login.RoutePattern!;
        var login = new LoginRequest { Email = credentials.EmailAddress, Password = credentials.Password };
        using var unconfirmed = await client.PostAsJsonAsync(loginUrl, login);
        unconfirmed.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var summary = (await inbox.GetMessagesAsync()).Single();
        (summary.From?.Address).Should().Be("noreply@localhost");
        summary.Subject.Should().Be("Confirm your email");
        summary.To.Single().Address.Should().Be(credentials.EmailAddress);
        var message = await inbox.GetMessageAsync(summary.Id);
        var body = XElement.Parse($"<body>{message.Html}</body>");
        var link = new Uri(body.Descendants("a").Single().Attribute("href")!.Value);
        link.GetLeftPart(UriPartial.Authority).Should().Be(client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        link.AbsolutePath.TrimStart('/').Should().Be(identity.RegisterController.ConfirmEmail.RoutePattern!.TrimStart('/'));
        using var confirmed = await client.GetAsync(link.PathAndQuery);
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);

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
