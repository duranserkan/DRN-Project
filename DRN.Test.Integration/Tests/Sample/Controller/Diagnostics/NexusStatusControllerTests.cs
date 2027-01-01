using DRN.Framework.Hosting.Nexus;
using DRN.Nexus.Hosted;
using DRN.Test.Integration.Helpers;
using DRN.Test.Integration.Tests.Sample.Controller.Helpers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace DRN.Test.Integration.Tests.Sample.Controller.Diagnostics;

public class NexusStatusControllerTests
{
    [Theory]
    [DataInline]
    public async Task Status_Should_Map_The_Nexus_Challenge_Without_Forwarding_Sample_Credentials(DrnTestContext context)
    {
        var probe = new StatusRequestProbe();
        var nexus = await context.ApplicationContext.CreateApplicationCoreAsync<NexusProgram>(null,
            builder => builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(probe)), bindDependencies: true);
        nexus.Services.GetRequiredService<IAppSettings>().IsDevelopmentEnvironment.Should().BeTrue();
        using var client = await context.ApplicationContext.CreateClientAsync<SampleProgram>();
        await AuthenticationHelper<SampleProgram>.AuthenticateClientAsync(client);

        using var response = await client.GetAsync(Get.Endpoint.Diagnostics.NexusStatus.Status.RoutePattern);

        probe.UpstreamStatus.Should().Be(401, "Nexus must challenge the status request");
        probe.ForwardedIdentity.Should().BeFalse();
        using var problem = await ProblemDetailsAssertions.ReadProblemAsync(response, 401);
        problem.RootElement.EnumerateObject().Select(property => property.Name).Should()
            .BeEquivalentTo(["type", "title", "status", "instance", "requestId"]);
    }

    private sealed class StatusRequestProbe : IStartupFilter
    {
        public int? UpstreamStatus { get; private set; }
        public bool ForwardedIdentity { get; private set; }

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, invoke) =>
            {
                var request = context.Request;
                if (request.Method == "GET" && request.Path == "/" + NexusEndpoints.Status)
                {
                    ForwardedIdentity |= request.Headers.ContainsKey("Authorization") || request.Headers.ContainsKey("Cookie");
                    context.Response.OnStarting(() =>
                    {
                        UpstreamStatus = context.Response.StatusCode;
                        return Task.CompletedTask;
                    });
                }
                return invoke(context);
            });
            next(app);
        };
    }

    [Theory]
    [DataInline]
    public async Task Status_Should_Forward_Nexus_Status_Code_And_Payload(DrnTestContext context)
    {
        using var client = await context.ApplicationContext.CreateClientAsync<SampleProgram>();
        await AuthenticationHelper<SampleProgram>.AuthenticateClientAsync(client);

        const string payload = """{"status":"starting"}""";
        var settings = context.GetRequiredService<IAppSettings>();
        var nexusStatusUrl = $"*{settings.NexusAppSettings.NexusAddress}/{NexusEndpoints.Status}";
        context.FlurlHttpTest.ForCallsTo(nexusStatusUrl).RespondWith(payload, (int)HttpStatusCode.Accepted);

        using var response = await client.GetAsync(Get.Endpoint.Diagnostics.NexusStatus.Status.RoutePattern);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await response.Content.ReadAsStringAsync()).Should().Be(payload);
    }
}
