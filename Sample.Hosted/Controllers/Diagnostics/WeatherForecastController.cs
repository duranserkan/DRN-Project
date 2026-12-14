using DRN.Framework.Hosting.HealthCheck;
using DRN.Framework.Hosting.Nexus;
using DRN.Framework.Utils.Models.Sample;

namespace Sample.Hosted.Controllers.Diagnostics;

[Route(Helpers.Get.Route.Diagnostics)]
public class WeatherForecastController(INexusClient nexusClient) : WeatherForecastControllerBase
{
    [HttpGet("Nexus")]
    [Authorize(Helpers.Get.Policy.TestPagesAccess)]
    public async Task<WeatherForecast[]?> GetNexusWeatherForecasts()
    {
        var response = await nexusClient.GetWeatherForecastAsync();

        return response.Payload;
    }
}
