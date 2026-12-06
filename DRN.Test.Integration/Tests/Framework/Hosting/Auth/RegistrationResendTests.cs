using System.Diagnostics;
using System.Net.Http.Json;
using System.Xml.Linq;
using DRN.Framework.Hosting.Identity;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using DRN.Test.Utils.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using EmailTransport = Microsoft.AspNetCore.Identity.UI.Services.IEmailSender;

namespace DRN.Test.Integration.Tests.Framework.Hosting.Auth;

public class RegistrationResendTests
{
    [Theory]
    [DataInline(StatusCodes.Status400BadRequest, false, null)]
    [DataInline(StatusCodes.Status429TooManyRequests, false, null)]
    [DataInline(StatusCodes.Status429TooManyRequests, false, "Please retry later.")]
    [DataInline(StatusCodes.Status503ServiceUnavailable, false, null)]
    [DataInline(StatusCodes.Status503ServiceUnavailable, true, null)]
    public async Task Resend_Form_Should_Preserve_A_Custom_Delegate_Rejection(DrnTestContext context, int status, bool throws, string? body)
    {
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
            services.AddSingleton<ResendRegistrationEmail>((http, _) =>
            {
                if (throws) throw new BadHttpRequestException("Queue unavailable.", status);
                http.Response.StatusCode = status;
                return body == null ? Task.CompletedTask : http.Response.WriteAsync(body);
            })));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        const string page = "/Identity/ResendConfirmationEmail";
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, page);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            { ["Email"] = "recipient@example.test", ["__RequestVerificationToken"] = token });

        using var response = await client.PostAsync(page, form);

        ((int)response.StatusCode).Should().Be(status);
        response.Headers.Location.Should().BeNull();
        if (body != null) (await response.Content.ReadAsStringAsync()).Should().Be(body);
    }

    [Theory]
    [DataInline]
    public async Task Concurrent_Registrations_Should_Acknowledge_Both_And_Send_One_Confirmation(DrnTestContext context)
    {
        var credentials = CredentialsProvider.GenerateCredentials();
        var email = credentials.EmailAddress;
        var sender = Substitute.For<IEmailSender<SampleUser>>();
        var deliveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sender.SendConfirmationLinkAsync(Arg.Any<SampleUser>(), email, Arg.Any<string>()).Returns(_ =>
        {
            deliveryStarted.TrySetResult();
            return releaseDelivery.Task;
        });
        var bothValidated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrivals = 0;
        var afterUniquenessCheck = Substitute.For<IUserValidator<SampleUser>>();
        afterUniquenessCheck.ValidateAsync(Arg.Any<UserManager<SampleUser>>(), Arg.Any<SampleUser>()).Returns(async call =>
        {
            if (call.Arg<SampleUser>().Email == email)
            {
                if (Interlocked.Increment(ref arrivals) == 2) bothValidated.TrySetResult();
                await bothValidated.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            return IdentityResult.Success;
        });
        context.AddToConfiguration("Identity:InitialSystemAdminEmail", "");
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            PageTestHelper.AddStubEmailSender(services, sender);
            services.AddSingleton(afterUniquenessCheck);
        }));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        var route = Get.Endpoint.User.Identity.RegisterController.Register.RoutePattern;
        var registration = new RegisterRequest { Email = email, Password = credentials.Password };
        var first = client.PostAsJsonAsync(route, registration);
        var second = client.PostAsJsonAsync(route, registration);
        try
        {
            await deliveryStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { releaseDelivery.TrySetResult(); }
        using var firstResponse = await first;
        using var secondResponse = await second;

        firstResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        secondResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await firstResponse.Content.ReadAsStringAsync()).Should().BeEmpty();
        (await secondResponse.Content.ReadAsStringAsync()).Should().BeEmpty();
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        (await users.Users.CountAsync(user => user.Email == email)).Should().Be(1);
        application.Services.GetRequiredService<RegistrationEmailQueue>().Requests.Complete();
        var worker = application.Services.GetServices<IHostedService>().OfType<RegistrationEmailWorker>().Single();
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        await sender.Received(1).SendConfirmationLinkAsync(Arg.Any<SampleUser>(), email, Arg.Any<string>());
    }

    [Theory]
    [DataInline(false, false)]
    [DataInline(true, false)]
    [DataInline(false, true)]
    [DataInline(true, true)]
    public async Task Setup_And_Public_Registration_Should_Share_Resend_Admissions(DrnTestContext context, bool confirmed, bool callerLimitReached)
    {
        var credentials = CredentialsProvider.GenerateCredentials();
        var email = credentials.EmailAddress;
        context.AddToConfiguration("Identity:InitialSystemAdminEmail", email);
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            services.Remove(services.Single(service => service.ServiceType == typeof(IHostedService) &&
                                                       service.ImplementationType == typeof(RegistrationEmailWorker)));
            PageTestHelper.AddStubEmailSender(services);
        }));
        // Bootstrap completion belongs to the database and survives account and role deletion.
        await context.ContainerContext.Postgres.Isolated.ApplyMigrationsAsync();
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = application.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        (await users.CreateAsync(new SampleUser { UserName = email, Email = email, EmailConfirmed = confirmed })).Succeeded.Should().BeTrue();
        var register = Get.Endpoint.User.Identity.RegisterController;
        if (callerLimitReached)
            for (var i = 0; i < 5; i++)
            {
                using var resend = await client.PostAsJsonAsync(register.ResendConfirmationEmail.RoutePattern,
                    new ResendConfirmationEmailRequest { Email = $"pending-{i}@example.test" });
                resend.StatusCode.Should().Be(HttpStatusCode.OK);
            }

        var ordinary = CredentialsProvider.GenerateCredentials().EmailAddress;
        foreach (var address in new[] { ordinary, email })
        {
            using var weak = await client.PostAsJsonAsync(register.Register.RoutePattern, new RegisterRequest { Email = address, Password = "aaaaaaaa" });
            weak.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var validation = await weak.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ValidationProblemDetails>();
            validation!.Errors.Keys.Should().BeEquivalentTo("PasswordRequiresDigit", "PasswordRequiresUpper", "PasswordRequiresNonAlphanumeric");
            using var valid = await client.PostAsJsonAsync(register.Register.RoutePattern, new RegisterRequest { Email = address, Password = credentials.Password });
            valid.StatusCode.Should().Be(HttpStatusCode.OK);
            (await valid.Content.ReadAsStringAsync()).Should().BeEmpty();
            using var repeated = await SubmitPageAsync(Get.Page.User.Register, new()
            {
                ["Input.Email"] = address, ["Input.Password"] = credentials.Password, ["Input.ConfirmPassword"] = credentials.Password
            });
            repeated.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            repeated.Headers.Location!.OriginalString.Should().Be(Get.Page.User.Login);
            (await client.GetStringAsync(repeated.Headers.Location)).Should().Contain("Check your inbox for account instructions.");
        }
        using var setup = await SubmitPageAsync(Get.Page.System.Setup, new() { ["Email"] = email });
        setup.StatusCode.Should().Be(HttpStatusCode.SeeOther);

        var requests = application.Services.GetRequiredService<RegistrationEmailQueue>().Requests;
        requests.Complete();
        var adminRequests = new List<bool>();
        await requests.RunAsync((request, _) =>
        {
            if (request.Email == email) adminRequests.Add(request.Key.IsRecovery);
            return Task.CompletedTask;
        }, Timeout.InfiniteTimeSpan);
        if (callerLimitReached) adminRequests.Should().BeEmpty();
        else adminRequests.Should().Equal(confirmed);

        async Task<HttpResponseMessage> SubmitPageAsync(string path, Dictionary<string, string> fields)
        {
            fields["__RequestVerificationToken"] = await PageTestHelper.GetAntiforgeryTokenAsync(client, path);
            using var form = new FormUrlEncodedContent(fields);
            return await client.PostAsync(path, form);
        }
    }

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
        Func<Task> directResend = () => resend(http, "direct@example.test");
        (await directResend.Should().ThrowAsync<BadHttpRequestException>()).Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        using var api = await client.PostAsJsonAsync(apiPath, new ResendConfirmationEmailRequest { Email = "api@example.test" });
        using var page = await SubmitFormAsync("form@example.test");
        var forgotPath = Get.Page.User.ForgotPassword;
        var forgotToken = await PageTestHelper.GetAntiforgeryTokenAsync(client, forgotPath);
        using var forgotForm = new FormUrlEncodedContent(new Dictionary<string, string>
            { ["Email"] = "recover@example.test", ["__RequestVerificationToken"] = forgotToken });
        using var forgot = await client.PostAsync(forgotPath, forgotForm);
        using var forgotApi = await client.PostAsJsonAsync(Get.Endpoint.User.Identity.PasswordController.Forgot.RoutePattern!,
            new ForgotPasswordRequest { Email = "recover@example.test" });
        forgotApi.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        api.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        page.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        forgot.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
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
        context.AddToConfiguration(new
        {
            DrnLocalizationSettings = new { Enabled = true, DefaultCulture = "en", SupportedCultures = new[] { "en", "de-CH", "tr" } }
        });
        var application = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
        {
            services.Configure<RequestLocalizationOptions>(options => options.ApplyCurrentCultureToResponseHeaders = true);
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
        response.Content.Headers.ContentLanguage.Should().Equal("tr");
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
