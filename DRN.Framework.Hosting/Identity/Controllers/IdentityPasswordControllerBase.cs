// This file is licensed to you under the MIT license.

using DRN.Framework.Hosting.Identity.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;

namespace DRN.Framework.Hosting.Identity.Controllers;

/// <summary>Provides the anonymous password recovery actions.</summary>
[ApiController]
public abstract class IdentityPasswordControllerBase<TUser> : ControllerBase
    where TUser : IdentityUser, new()
{
    [AllowAnonymous]
    [HttpPost(nameof(Reset))]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual async Task<IResult> Reset([FromBody] ResetPasswordRequest resetRequest)
    {
        if (!ModelState.IsValid)
            return TypedResults.ValidationProblem(new ValidationProblemDetails(ModelState).Errors);

        var users = HttpContext.RequestServices.GetRequiredService<UserManager<TUser>>();
        var result = await IdentityPasswordRecovery.ResetAsync(users, resetRequest.Email, resetRequest.ResetCode, resetRequest.NewPassword);

        if (!result.Succeeded)
            return IdentityApiHelper.CreateValidationProblem(result);

        return TypedResults.Ok();
    }

    [AllowAnonymous]
    [HttpPost(nameof(Forgot))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual Task<IResult> Forgot([FromBody] ForgotPasswordRequest resetRequest)
    {
        if (!ModelState.IsValid)
            return Task.FromResult<IResult>(TypedResults.ValidationProblem(new ValidationProblemDetails(ModelState).Errors));

        return Task.FromResult<IResult>(IdentityEmailDelivery.QueuePasswordResetCode<TUser>(HttpContext, resetRequest.Email) switch
        {
            IdentityEmailAdmission.InvalidEmail => IdentityApiHelper.CreateValidationProblem("InvalidEmail", "Enter a valid email address."),
            IdentityEmailAdmission.QueueUnavailable => TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable),
            _ => TypedResults.Ok()
        });
    }
}
