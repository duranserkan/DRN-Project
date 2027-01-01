using System.Net.Http.Json;
using System.Xml.Linq;
using DRN.Framework.Hosting.DrnProgram;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Nexus;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Nexus.Domain.NexusIdentity.Users;
using DRN.Nexus.Hosted;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Controller.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using NexusGet = DRN.Nexus.Hosted.Helpers.Get;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Sample.Pages.User;

public class MailpitIdentityDeliveryTests
{
    [Theory]
    [DataInline]
    public Task Sample_Email_Change_Should_Require_The_Delivered_Razor_Form(DrnTestContext context)
    {
        var identity = Get.Endpoint.User.Identity;
        var management = identity.ManagementController;
        return AssertEmailChangeAsync<SampleProgram, SampleUser>(context, identity.LoginController.Login,
            management.GetAntiforgeryToken, management.PostInfo, management.GetInfo, Get.Page.User.ConfirmEmail);
    }

    [Theory]
    [DataInline]
    public Task Nexus_Email_Change_Should_Require_The_Delivered_Controller_Form(DrnTestContext context)
    {
        var identity = NexusGet.Endpoint.User.Identity;
        var management = identity.ManagementController;
        return AssertEmailChangeAsync<NexusProgram, NexusUser>(context, identity.LoginController.Login,
            management.GetAntiforgeryToken, management.PostInfo, management.GetInfo, "/" + NexusEndpoints.Identity.ConfirmEmail);
    }

    private static async Task AssertEmailChangeAsync<TProgram, TUser>(DrnTestContext context, ApiEndpoint login,
        ApiEndpoint antiforgery, ApiEndpoint postInfo, ApiEndpoint getInfo, string confirmPath)
        where TProgram : DrnProgramBase<TProgram>, IDrnProgram, new()
        where TUser : IdentityUser, new()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var inbox = await context.ContainerContext.Mailpit.StartAsync(cancellationToken: cancellationToken);
        var clock = new MfaTestClock();
        var application = context.ApplicationContext.CreateApplication<TProgram>(builder => builder.ConfigureServices(clock.Register));
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        HttpClient NewSession() => application.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        var credentials = CredentialsProvider.GenerateCredentials();
        var original = credentials.EmailAddress;
        var destination = CredentialsProvider.GenerateCredentials().EmailAddress;
        using var seed = application.Services.CreateScope();
        var users = seed.ServiceProvider.GetRequiredService<UserManager<TUser>>();
        var user = await PageTestHelper.CreateConfirmedUserAsync(users, original, credentials.Password);
        var key = await PageTestHelper.EnableMfaAsync(users, user);

        using var client = NewSession();
        await SignInAsync(client, original);
        var proof = (await client.GetFromJsonAsync<AntiforgeryTokenResponse>(antiforgery.RoutePattern, cancellationToken))!;
        using var change = new HttpRequestMessage(HttpMethod.Post, postInfo.RoutePattern)
        {
            Content = JsonContent.Create(new InfoRequest { OldPassword = credentials.Password, NewEmail = destination })
        };
        change.Headers.Add(proof.HeaderName, proof.RequestToken);
        using var requested = await client.SendAsync(change, cancellationToken);
        requested.StatusCode.Should().Be(HttpStatusCode.OK);
        ((await requested.Content.ReadFromJsonAsync<InfoResponse>(cancellationToken))!.Email == original).Should().BeTrue();

        var summary = await AuthenticationHelper.WaitForRegistrationEmailAsync(inbox, destination);
        (summary.To.Single().Address == destination).Should().BeTrue();
        var message = await inbox.GetMessageAsync(summary.Id, cancellationToken);
        var link = ReadDeliveredLink(client, message.Html, confirmPath);
        using var preview = await client.GetAsync(link, cancellationToken);
        preview.StatusCode.Should().Be(HttpStatusCode.OK);
        var form = PageTestHelper.ReadConfirmationForm(await preview.Content.ReadAsStringAsync(cancellationToken));
        (form.Attribute("action")?.Value == confirmPath).Should().BeTrue();
        await AssertOwnershipAsync(client, original, destination);

        using var confirmed = await PageTestHelper.SubmitConfirmationFormAsync(client, form, browser: true);
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        using var fresh = NewSession();
        await SignInAsync(fresh, destination);
        await AssertOwnershipAsync(fresh, destination, original);

        async Task AssertOwnershipAsync(HttpClient browser, string current, string unused)
        {
            var info = await browser.GetFromJsonAsync<InfoResponse>(getInfo.RoutePattern, cancellationToken);
            (info!.Email == current).Should().BeTrue();
            using var scope = application.Services.CreateScope();
            var persisted = scope.ServiceProvider.GetRequiredService<UserManager<TUser>>();
            var owner = await persisted.FindByEmailAsync(current);
            Assert.NotNull(owner);
            owner.Id.Should().Be(user.Id);
            owner.EmailConfirmed.Should().BeTrue();
            (owner.Email == current && owner.UserName == current).Should().BeTrue();
            (await persisted.FindByEmailAsync(unused) == null).Should().BeTrue();
        }

        async Task SignInAsync(HttpClient browser, string address)
        {
            using var signedIn = await browser.PostAsJsonAsync(login.RoutePattern + "?useCookies=true", new LoginRequest
            {
                Email = address, Password = credentials.Password, TwoFactorCode = clock.Next(key)
            }, cancellationToken);
            signedIn.StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    [Theory]
    [DataInline]
    public async Task Registered_User_Should_Confirm_Delivered_Link_And_Sign_In_With_Mfa(DrnTestContext context)
    {
        context.AddToConfiguration("AllowedHosts", "identity.example");
        var cancellationToken = TestContext.Current.CancellationToken;
        var inbox = await context.ContainerContext.Mailpit.StartAsync(cancellationToken: cancellationToken);
        var application = context.ApplicationContext.CreateApplication<SampleProgram>();
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { BaseAddress = new Uri("https://identity.example:8443"), AllowAutoRedirect = false });
        var credentials = CredentialsProvider.GenerateCredentials();
        var identity = Get.Endpoint.User.Identity;
        using var registration = await client.PostAsJsonAsync(identity.RegisterController.Register.RoutePattern!,
            new RegisterEmailRequest { Email = credentials.EmailAddress }, cancellationToken);
        registration.StatusCode.Should().Be(HttpStatusCode.OK);

        var loginUrl = identity.LoginController.Login.RoutePattern!;
        var login = new LoginRequest { Email = credentials.EmailAddress, Password = credentials.Password };
        using var unconfirmed = await client.PostAsJsonAsync(loginUrl, login, cancellationToken);
        unconfirmed.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var summary = await AuthenticationHelper.WaitForRegistrationEmailAsync(inbox, credentials.EmailAddress);
        summary.Subject.Should().Be("Confirm your email address for Sample");
        (summary.To.Single().Address == credentials.EmailAddress).Should().BeTrue();
        var message = await inbox.GetMessageAsync(summary.Id, cancellationToken);
        var link = ReadDeliveredLink(client, message.Html, Get.Page.User.ConfirmEmail);
        using var preview = await client.GetAsync(link.PathAndQuery, cancellationToken);
        preview.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await preview.Content.ReadAsStringAsync(cancellationToken);
        var form = PageTestHelper.ReadConfirmationForm(html);
        (form.Attribute("action")?.Value == link.AbsolutePath).Should().BeTrue();
        var credentialsOnly = form.Descendants("input").Where(input => input.Attribute("name")!.Value is "userId" or "code")
            .ToDictionary(input => input.Attribute("name")!.Value, input => input.Attribute("value")!.Value);
        credentialsOnly.Keys.Should().BeEquivalentTo(["userId", "code"]);
        using var missingProof = new FormUrlEncodedContent(credentialsOnly);
        using var rejected = await client.PostAsync(link.AbsolutePath, missingProof, cancellationToken);
        rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var confirmed = await RazorPageForm.PostAsync(client, link.AbsolutePath, credentialsOnly,
            RazorPageForm.ReadAntiforgeryToken(form.ToString()), cancellationToken);
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        confirmed.Headers.CacheControl!.NoStore.Should().BeTrue();
        confirmed.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
        confirmed.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        (await confirmed.Content.ReadAsStringAsync(cancellationToken)).Should().Contain("Email confirmed")
            .And.Contain($"href=\"{Get.Page.User.ForgotPassword}\"")
            .And.Contain($"href=\"{Get.Page.User.Login}\"").And.Contain("Skip to message")
            .And.NotContain("Resend confirmation email");

        using var beforeReset = await client.PostAsJsonAsync(loginUrl, login, cancellationToken);
        beforeReset.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var resetSummary = await inbox.WaitForMessageAsync(item => item.Subject == "Set or reset your password" &&
            item.To.Any(recipient => recipient.Address == credentials.EmailAddress), TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var resetMessage = await inbox.GetMessageAsync(resetSummary.Id, cancellationToken);
        var resetUrl = ReadDeliveredLink(client, resetMessage.Html, Get.Page.User.ResetPassword);
        await AuthenticationHelper.SetPasswordFromLinkAsync(client, resetUrl, credentials);
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var user = (await users.FindByEmailAsync(credentials.EmailAddress))!;
        (await users.IsEmailConfirmedAsync(user)).Should().BeTrue();
        var key = await PageTestHelper.EnableMfaAsync(users, user);
        using var signedIn = await client.PostAsJsonAsync(loginUrl, new LoginRequest
        {
            Email = credentials.EmailAddress,
            Password = credentials.Password,
            TwoFactorCode = TotpUtils.GenerateTotpCode(key)
        }, cancellationToken);
        signedIn.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static Uri ReadDeliveredLink(HttpClient client, string html, string expectedPath)
    {
        var body = XElement.Parse($"<body>{html}</body>");
        var link = new Uri(body.Descendants("a").Single().Attribute("href")!.Value);
        (link.GetLeftPart(UriPartial.Authority) == client.BaseAddress!.GetLeftPart(UriPartial.Authority)).Should().BeTrue();
        (link.AbsolutePath == expectedPath).Should().BeTrue("the delivered link must target {0}", expectedPath);
        return link;
    }
}
