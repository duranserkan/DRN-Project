using System.Diagnostics;
using System.Net.Http.Json;
using System.Xml.Linq;
using DRN.Framework.Hosting.Identity;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using DRN.Test.Utils.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.Extensions.Hosting;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using EmailTransport = Microsoft.AspNetCore.Identity.UI.Services.IEmailSender;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class RegistrationResendTests
{
    [Theory]
    [DataInline]
    public async Task Full_Queue_Should_Return_503_From_Both_Entry_Points_Without_Unhandled_Exception_Events(DrnTestContext context)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            // Keep real admissions outstanding while both public routes run against the same queue.
            services.Remove(services.Single(service => service.ServiceType == typeof(IHostedService) &&
                                                       service.ImplementationType == typeof(RegistrationEmailWorker)));
            PageTestHelper.AddStubEmailSender(services);
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        const string formPath = "/Identity/ResendConfirmationEmail";
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, formPath);
        var listener = (DiagnosticListener)application.Services.GetRequiredService<DiagnosticSource>();
        var events = Substitute.For<IObserver<KeyValuePair<string, object?>>>();
        using var subscription = listener.Subscribe(events, name => name == "Microsoft.AspNetCore.Diagnostics.UnhandledException");
        var resend = application.Services.GetRequiredService<ResendRegistrationEmail>();
        var http = new DefaultHttpContext();
        var apiPath = Get.Endpoint.User.Identity.RegisterController.ResendConfirmationEmail.RoutePattern!;
        for (var i = 1; i <= 6; i++)
        {
            using var acknowledgement = i % 2 == 0
                ? await SubmitFormAsync($"caller-{i}@example.test")
                : await client.PostAsJsonAsync(apiPath, new ResendConfirmationEmailRequest { Email = $"caller-{i}@example.test" });
            if (i % 2 == 0)
            {
                acknowledgement.StatusCode.Should().Be(HttpStatusCode.SeeOther);
                acknowledgement.Headers.Location!.OriginalString.Should().Be(formPath);
            }
            else
            {
                acknowledgement.StatusCode.Should().Be(HttpStatusCode.OK);
                (await acknowledgement.Content.ReadAsStringAsync()).Should().BeEmpty();
            }
            if (i == 1)
            {
                using var duplicate = await SubmitFormAsync("CALLER-1@EXAMPLE.TEST");
                duplicate.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            }
        }
        // Five shared admissions plus 123 from independent callers fill the queue.
        for (var i = 0; i < 123; i++)
        {
            http.Connection.RemoteIpAddress = IPAddress.Parse($"192.0.2.{i + 1}");
            await resend(http, $"pending-{i}@example.test");
            http.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        }
        await resend(http, "direct@example.test");
        http.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        using var api = await client.PostAsJsonAsync(apiPath, new ResendConfirmationEmailRequest { Email = "api@example.test" });
        using var page = await SubmitFormAsync("form@example.test");
        api.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        page.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        events.DidNotReceiveWithAnyArgs().OnNext(default);
        var requests = application.Services.GetRequiredService<RegistrationEmailQueue>().Requests;
        requests.Complete();
        var emails = new List<string>();
        await requests.RunAsync((request, _) =>
        {
            emails.Add(request.Email);
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan);
        emails.Should().HaveCount(128);
        emails.Take(5).Should().Equal("caller-1@example.test", "caller-2@example.test", "caller-3@example.test",
            "caller-4@example.test", "caller-5@example.test");

        async Task<HttpResponseMessage> SubmitFormAsync(string email)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                { ["Email"] = email, ["__RequestVerificationToken"] = token });
            return await client.PostAsync(formPath, form);
        }
    }

    [Theory]
    [DataInline(255)]
    [DataInline(256)]
    public async Task Queued_Razor_Email_Should_Use_Request_Cultures_And_Application_Routes_For_Legacy_Addresses(
        DrnTestContext context, int addressLength)
    {
        const string pathBase = "/gateway";
        var domain = $"@{new string('d', 60)}.{new string('d', 60)}.{new string('d', 60)}.example.org";
        var email = new string('a', addressLength - domain.Length) + domain;
        var delivered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = Substitute.For<EmailTransport>();
        transport.SendEmailAsync(email, Arg.Any<string>(), Arg.Any<string>()).Returns(call =>
        {
            delivered.TrySetResult(call.ArgAt<string>(2));
            return Task.CompletedTask;
        });
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<IStartupFilter>(new PathBaseStartupFilter(pathBase));
            services.AddSingleton(new SmtpEmailSettings
                { FromAddress = "noreply@example.test", Host = "smtp.example.test", Port = 587 });
            services.AddSingleton(transport);
            services.AddRazorPages().ConfigureApplicationPartManager(parts =>
                parts.ApplicationParts.Insert(0, new CompiledRazorAssemblyPart(typeof(TestUtilsPlaceholderProgram).Assembly)));
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        (await users.CreateAsync(new SampleUser { Email = email, UserName = email })).Succeeded.Should().BeTrue();

        const string formPath = pathBase + "/Identity/ResendConfirmationEmail";
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, formPath);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            { ["Email"] = email, ["__RequestVerificationToken"] = token });
        using var response = await client.PostAsync(formPath + "?culture=de-CH&ui-culture=tr", form);
        response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        var message = XElement.Parse(await delivered.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        message.Attribute("lang")!.Value.Should().Be("tr");
        message.Attribute("data-culture")!.Value.Should().Be("de-CH");
        var links = message.Elements("a").ToArray();
        links[0].Value.Should().Be("E-postayı doğrula");
        var confirm = new Uri(links[0].Attribute("href")!.Value);
        confirm.GetLeftPart(UriPartial.Authority).Should().Be(client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        confirm.AbsolutePath.Should().Be(pathBase + "/" + Get.Endpoint.User.Identity.RegisterController.ConfirmEmail.RoutePattern!.TrimStart('/'));
        links[1].Attribute("href")!.Value.Should().Be(pathBase + Get.Page.User.Login);
    }
}
