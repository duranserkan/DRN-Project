using DRN.Framework.Hosting.Nexus;

namespace Sample.Hosted.Controllers.Diagnostics;

[ApiController]
[Authorize(Get.Policy.TestPagesAccess)]
[Route(Get.Route.Diagnostics)]
public class NexusStatusController(INexusClient client) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(200)]
    public async Task<ActionResult<string>> Status()
    {
        var response = await client.GetStatusAsync();

        return StatusCode(response.HttpStatus, response.Payload);
    }
}
