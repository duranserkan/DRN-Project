using DRN.Framework.Hosting.Nexus;
using DRN.Test.Integration.Tests.Sample.Controller.Helpers;

namespace DRN.Test.Integration.Tests.Sample.Controller.Diagnostics;

public class NexusStatusControllerTests
{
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
