using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Hosting.Identity.Controllers;
using DRN.Framework.Hosting.Identity.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Sample.Hosted.Identity;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Hosted.Controllers.User;

[Route(ControllerRoutes.User)]
public class SampleIdentityLoginController : IdentityLoginControllerBase<SampleUser>;

[Route(ControllerRoutes.User)]
public class SampleIdentityPasswordController : IdentityPasswordControllerBase<SampleUser>;

[Route(ControllerRoutes.User)]
public class SampleIdentityManagementController : IdentityManagementControllerBase<SampleUser>
{
    [Sensitive(false, Justification = "Email confirmation endpoint descriptor.")]
    public override ApiEndpoint EmailEndpoint => Get.Endpoint.User.Identity.RegisterController.ConfirmEmail;

    protected override async Task<bool> CanSendEmailChangeAsync(string address) =>
        !await HttpContext.RequestServices.GetRequiredService<InitialAdminRegistration>().IsReservedAsync(address, HttpContext.RequestAborted);
}

[Route(ControllerRoutes.User)]
public class SampleIdentityRegisterController(InitialAdminRegistration initialAdmin) : IdentityRegisterControllerBase<SampleUser>
{
    [Sensitive(false, Justification = "Email confirmation endpoint descriptor.")]
    public override ApiEndpoint EmailEndpoint => Get.Endpoint.User.Identity.RegisterController.ConfirmEmail;

    public override async Task<IResult> Register([FromBody] RegisterRequest registration)
    {
        if (!ModelState.IsValid)
            return TypedResults.ValidationProblem(new ValidationProblemDetails(ModelState).Errors);
        var result = await initialAdmin.RegisterAsync(HttpContext, registration.Email, registration.Password);
        return result.Succeeded ? TypedResults.Ok() : IdentityApiHelper.CreateValidationProblem(result);
    }

    protected override async Task<IdentityResult> ConfirmAccountEmailAsync(UserManager<SampleUser> users, SampleUser user, string code, string? changedEmail) =>
        await initialAdmin.TryConfirmAsync(HttpContext, user, code, changedEmail) ?? await base.ConfirmAccountEmailAsync(users, user, code, changedEmail);
}
