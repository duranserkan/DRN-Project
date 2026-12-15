using DRN.Framework.Utils.Auth;
using DRN.Framework.Utils.Logging;

namespace Sample.Hosted.Controllers.Sample;

[ApiController]
[Authorize(Get.Policy.TestPagesAccess)]
[Route(Get.Route.Sample)]
public class PrivateController(IScopedUser scopedUser, IScopedLog scopedLog) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(200)]
    public ActionResult<IScopedUser> Authorized() => Ok(scopedUser);

    [AllowAnonymous]
    [HttpGet("anonymous")]
    [ProducesResponseType(200)]
    public ActionResult<IScopedUser> Anonymous() =>
        ScopeContext.Settings.IsDevelopmentEnvironment && !scopedUser.Authenticated ? Ok(scopedUser) : NotFound();

    [HttpGet("scope-summary")]
    [ProducesResponseType(200)]
    public ActionResult<ScopeSummary> Context() => Ok(ScopeContext.Value.GetScopeSummary());

    [AllowAnonymous]
    [HttpGet("validate-scope")]
    [ProducesResponseType(200)]
    public ActionResult<bool> ValidateScope()
    {
        if (!ScopeContext.Settings.IsDevelopmentEnvironment) return NotFound();
        var isValid = ScopeContext.TraceId == HttpContext.TraceIdentifier
                      && ScopeContext.User == scopedUser
                      && ScopeContext.User.Principal == User
                      && ScopeContext.Log == scopedLog;

        if (!isValid)
            ScopeContext.Problem.Configuration("InvalidScope");

        return Ok();
    }
}
