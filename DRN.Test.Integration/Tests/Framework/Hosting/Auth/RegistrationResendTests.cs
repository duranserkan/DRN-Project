using System.Diagnostics;
using System.Net.Http.Json;
using System.Xml.Linq;
using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Identity;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using DRN.Test.Utils.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using EmailTransport = Microsoft.AspNetCore.Identity.UI.Services.IEmailSender;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class RegistrationResendTests
{
    private static readonly string[] SupportedCultures = ["en", "de-CH", "tr"];

    [Theory]
    [DataInline]
    public async Task Full_Queue_Should_Return_503_For_Resend_And_Password_Recovery_Without_Unhandled_Exception_Events(DrnTestContext context)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            // Keep real admissions outstanding while the public routes run against the same queue.
            services.Remove(services.Single(service => service.ServiceType == typeof(IHostedService) &&
                                                       service.ImplementationType == typeof(RegistrationEmailWorker)));
            PageTestHelper.AddStubEmailSender(services);
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        var formPath = Get.Page.User.ResendConfirmationEmail;
        var cancellationToken = TestContext.Current.CancellationToken;
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, formPath);
        var listener = (DiagnosticListener)application.Services.GetRequiredService<DiagnosticSource>();
        var events = Substitute.For<IObserver<KeyValuePair<string, object?>>>();
        using var subscription = listener.Subscribe(events, name => name == "Microsoft.AspNetCore.Diagnostics.UnhandledException");
        var confirmEndpoint = Get.Endpoint.User.Identity.RegisterController.ConfirmEmail;
        var http = new DefaultHttpContext { RequestServices = application.Services, RequestAborted = cancellationToken };
        var apiPath = Get.Endpoint.User.Identity.RegisterController.ResendConfirmationEmail.RoutePattern!;
        for (var i = 1; i <= 6; i++)
        {
            using var acknowledgement = i % 2 == 0
                ? await SubmitFormAsync($"caller-{i}@example.test")
                : await client.PostAsJsonAsync(apiPath, new ResendConfirmationEmailRequest { Email = $"caller-{i}@example.test" }, cancellationToken);
            if (i % 2 == 0)
            {
                acknowledgement.StatusCode.Should().Be(HttpStatusCode.SeeOther);
                acknowledgement.Headers.Location!.OriginalString.Should().Be(formPath);
            }
            else
            {
                acknowledgement.StatusCode.Should().Be(HttpStatusCode.OK);
                (await acknowledgement.Content.ReadAsStringAsync(cancellationToken)).Should().BeEmpty();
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
            IdentityEmailDelivery.QueueRegistrationInstructions<SampleUser>(http, $"pending-{i}@example.test", confirmEndpoint)
                .Should().Be(IdentityEmailAdmission.Acknowledged);
        }
        IdentityEmailDelivery.QueueRegistrationInstructions<SampleUser>(http, "direct@example.test", confirmEndpoint)
            .Should().Be(IdentityEmailAdmission.QueueUnavailable);
        using var api = await client.PostAsJsonAsync(apiPath, new ResendConfirmationEmailRequest { Email = "api@example.test" }, cancellationToken);
        using var page = await SubmitFormAsync("form@example.test");
        using var forgotApi = await client.PostAsJsonAsync(Get.Endpoint.User.Identity.PasswordController.Forgot.RoutePattern!,
            new ForgotPasswordRequest { Email = "recover@example.test" }, cancellationToken);
        forgotApi.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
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
        }, Timeout.InfiniteTimeSpan, cancellationToken: TestContext.Current.CancellationToken);
        emails.Should().HaveCount(128);
        emails.Take(5).Should().Equal("caller-1@example.test", "caller-2@example.test", "caller-3@example.test",
            "caller-4@example.test", "caller-5@example.test");

        async Task<HttpResponseMessage> SubmitFormAsync(string email)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                { ["Email"] = email, ["__RequestVerificationToken"] = token });
            return await client.PostAsync(formPath, form, cancellationToken);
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
        context.AddToConfiguration(new
        {
            DrnLocalizationSettings = new { Enabled = true, DefaultCulture = "en", SupportedCultures }
        });
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            services.Configure<RequestLocalizationOptions>(options => options.ApplyCurrentCultureToResponseHeaders = true);
            services.AddSingleton<IStartupFilter>(new PathBaseStartupFilter(pathBase));
            services.AddSingleton(new SmtpEmailSettings
                { FromAddress = "noreply@example.test", Host = "smtp.example.test", Port = 587 });
            services.AddSingleton(transport);
            services.AddTransient<IEmailSender<SampleUser>, RazorTestConfirmationEmailSender>();
            services.AddRazorPages().ConfigureApplicationPartManager(parts =>
                parts.ApplicationParts.Insert(0, new CompiledRazorAssemblyPart(typeof(TestUtilsPlaceholderProgram).Assembly)));
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        (await users.CreateAsync(new SampleUser { Email = email, UserName = email })).Succeeded.Should().BeTrue();

        var formPath = pathBase + Get.Page.User.ResendConfirmationEmail;
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, formPath);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            { ["Email"] = email, ["__RequestVerificationToken"] = token });
        using var response = await client.PostAsync(formPath + "?culture=de-CH&ui-culture=tr", form, TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        response.Content.Headers.ContentLanguage.Should().Equal("tr");
        var message = XElement.Parse(await delivered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        message.Attribute("lang")!.Value.Should().Be("tr");
        message.Attribute("data-culture")!.Value.Should().Be("de-CH");
        message.Element("p")!.Value.Should().Be(scope.ServiceProvider.GetRequiredService<IAppSettings>().ApplicationName);
        var links = message.Elements("a").ToArray();
        links[0].Value.Should().Be("E-postayı doğrula");
        var confirm = new Uri(links[0].Attribute("href")!.Value);
        confirm.GetLeftPart(UriPartial.Authority).Should().Be(client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        var routes = application.Services.GetRequiredService<LinkGenerator>();
        var formPage = application.Services.GetRequiredService<IOptions<DrnPageOptions>>().Value.Confirmation.FormPage;
        formPage.Should().NotBeNullOrWhiteSpace();
        confirm.AbsolutePath.Should().Be(pathBase + routes.GetPathByPage(formPage!));
        links[1].Attribute("href")!.Value.Should().Be(pathBase + routes.GetPathByPage(Get.Page.User.Login));
    }

    private sealed class RazorTestConfirmationEmailSender(EmailTransport transport, IServiceProvider services)
        : IEmailSender<SampleUser>
    {
        public async Task SendConfirmationLinkAsync(SampleUser user, string email, string confirmationLink)
        {
            var http = services.GetService<IHttpContextAccessor>()?.HttpContext ?? new DefaultHttpContext { RequestServices = services };
            var action = new ActionContext(http, http.GetRouteData(), new ActionDescriptor());
            var view = services.GetRequiredService<IRazorViewEngine>()
                .GetView(null, "/Areas/Identity/Pages/Shared/_ConfirmationEmail.cshtml", isMainPage: false).View
                ?? throw new InvalidOperationException("The test confirmation email template could not be found.");
            var data = new ViewDataDictionary<string>(services.GetRequiredService<IModelMetadataProvider>(), action.ModelState)
                { Model = WebUtility.HtmlDecode(confirmationLink) };
            await using var writer = new StringWriter();
            var tempData = services.GetRequiredService<ITempDataDictionaryFactory>().GetTempData(http);
            await view.RenderAsync(new ViewContext(action, view, data, tempData, writer, new HtmlHelperOptions()));
            await transport.SendEmailAsync(email, "Confirm your email", writer.ToString());
        }

        public Task SendPasswordResetLinkAsync(SampleUser user, string email, string resetLink) => Task.CompletedTask;
        public Task SendPasswordResetCodeAsync(SampleUser user, string email, string resetCode) => Task.CompletedTask;
    }
}
