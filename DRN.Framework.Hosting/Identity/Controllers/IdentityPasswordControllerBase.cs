// This file is licensed to you under the MIT license.

using DRN.Framework.Hosting.Identity.Services;
using DRN.Framework.Utils.Scope;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.AspNetCore.Mvc;

namespace DRN.Framework.Hosting.Identity.Controllers;

/// <summary>Provides the anonymous password recovery actions.</summary>
[ApiController]
public abstract class IdentityPasswordControllerBase<TUser> : ControllerBase
    where TUser : IdentityUser, new()
{
    private readonly UserManager<TUser> _userManager;
    private readonly IEmailSender<TUser> _emailSender;

    protected IdentityPasswordControllerBase()
    {
        var sp = ScopeContext.Services;
        _userManager = sp.GetRequiredService<UserManager<TUser>>();
        _emailSender = sp.GetRequiredService<IEmailSender<TUser>>();
    }

    [AllowAnonymous]
    [HttpLogging(HttpLoggingFields.RequestProperties)]
    [HttpPost(nameof(Reset))]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual async Task<IResult> Reset([FromBody] ResetPasswordRequest resetRequest)
    {
        if (!ModelState.IsValid)
            return TypedResults.ValidationProblem(new ValidationProblemDetails(ModelState).Errors);

        var result = await IdentityPasswordRecovery.ResetAsync(_userManager, resetRequest.Email, resetRequest.ResetCode, resetRequest.NewPassword);

        if (!result.Succeeded)
            return IdentityApiHelper.CreateValidationProblem(result);

        return TypedResults.Ok();
    }

    [AllowAnonymous]
    [HttpLogging(HttpLoggingFields.RequestProperties)]
    [HttpPost(nameof(Forgot))]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public virtual async Task<IResult> Forgot([FromBody] ForgotPasswordRequest resetRequest)
    {
        if (!ModelState.IsValid)
            return TypedResults.ValidationProblem(new ValidationProblemDetails(ModelState).Errors);

        await IdentityPasswordRecovery.SendCodeAsync(HttpContext, _userManager, _emailSender, resetRequest.Email);
        return TypedResults.Ok();
    }
}
