using DRN.Nexus.Hosted;
using DRN.Test.Integration.Tests.Sample.Controller.Helpers;
using Get = DRN.Nexus.Hosted.Helpers.Get;

namespace DRN.Test.Integration.Tests.Nexus.Controller;

public class WeatherForecastControllerTests
{
    [Theory]
    [DataInline]
    public async Task PrivateAction_Should_Require_Authentication(DrnTestContext context)
    {
        using var client = await context.ApplicationContext.CreateClientAsync<NexusProgram>();
        var path = Get.Endpoint.Sample.WeatherForecast.Private.RoutePattern;
        using var anonymous = await client.GetAsync(path);
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        await AuthenticationHelper<NexusProgram>.AuthenticateClientAsync(client);
        var authorized = await client.GetStringAsync(path);
        authorized.Should().Be("authorized");
    }
}
