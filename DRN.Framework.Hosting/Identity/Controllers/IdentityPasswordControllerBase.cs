// This file is licensed to you under the MIT license.

using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Hosting.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;

namespace DRN.Framework.Hosting.Identity.Controllers;

/// <summary>Provides the anonymous password recovery actions.</summary>
[ApiController]
[IdentityRequest]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public abstract class IdentityPasswordControllerBase<TUser> : ControllerBase
    where TUser : class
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
        var result = await IdentityPasswordRecovery.ResetAsync(users, resetRequest.Email, resetRequest.ResetCode, resetRequest.NewPassword, HttpContext);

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

        var admission = IdentityEmailDelivery.QueuePasswordResetCode<TUser>(HttpContext, resetRequest.Email);
        return Task.FromResult(IdentityApiHelper.CreateEmailAdmissionResult(admission));
    }
}
