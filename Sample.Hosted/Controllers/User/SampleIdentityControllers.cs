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

    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public override async Task<IResult> Register([FromBody] RegisterRequest registration)
    {
        if (!ModelState.IsValid)
            return TypedResults.ValidationProblem(new ValidationProblemDetails(ModelState).Errors);

        var users = HttpContext.RequestServices.GetRequiredService<SignInManager<SampleUser>>().UserManager;
        if (!IdentityApiHelper.IsValidEmail(registration.Email))
            return IdentityApiHelper.CreateValidationProblem(IdentityResult.Failed(users.ErrorDescriber.InvalidEmail(registration.Email)));

        // Validate RegisterRequest.Password for API contract compatibility.
        // Sample accounts set their password via an emailed reset code after email confirmation.
        if (registration.Password is null)
            return IdentityApiHelper.CreateValidationProblem(IdentityResult.Failed(users.ErrorDescriber.PasswordTooShort(users.Options.Password.RequiredLength)));

        var passwordValidation = await ValidatePasswordAsync(users, registration.Email, registration.Password);
        if (!passwordValidation.Succeeded)
            return IdentityApiHelper.CreateValidationProblem(passwordValidation);

        var result = await initialAdmin.RegisterAsync(HttpContext, registration.Email);
        if (result.QueueUnavailable)
            return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
        return result.Succeeded ? TypedResults.Ok() : IdentityApiHelper.CreateValidationProblem(result.IdentityResult);
    }

    private static async Task<IdentityResult> ValidatePasswordAsync(UserManager<SampleUser> users, string email, string password)
    {
        var candidate = new SampleUser { UserName = email, Email = email };
        List<IdentityError>? errors = null;
        foreach (var validator in users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(users, candidate, password);
            if (result.Succeeded) continue;
            errors ??= [];
            errors.AddRange(result.Errors);
        }
        return errors == null ? IdentityResult.Success : IdentityResult.Failed([.. errors]);
    }

    protected override async Task<IdentityResult> ConfirmAccountEmailAsync(UserManager<SampleUser> users, SampleUser user, string code, string? changedEmail) =>
        await initialAdmin.TryConfirmAsync(HttpContext, user, code, changedEmail) ?? await base.ConfirmAccountEmailAsync(users, user, code, changedEmail);
}
