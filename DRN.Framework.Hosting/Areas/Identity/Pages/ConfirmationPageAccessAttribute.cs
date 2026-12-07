using DRN.Framework.Hosting.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace DRN.Framework.Hosting.Areas.Identity.Pages;

[AttributeUsage(AttributeTargets.Class)]
internal sealed class ConfirmationPageAccessAttribute(bool resendForm = false) : Attribute, IAuthorizationFilter, IOrderedFilter
{
    // Select the public route response before Razor Pages validates an unsafe method's antiforgery token.
    public int Order => 0;

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        if (!resendForm || http.RequestServices.GetService<ResendRegistrationEmail>() == null)
        {
            context.Result = new NotFoundResult();
            return;
        }
        var method = http.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsPost(method)) return;
        http.Response.Headers.Allow = "GET, HEAD, POST";
        context.Result = new StatusCodeResult(StatusCodes.Status405MethodNotAllowed);
    }
}
