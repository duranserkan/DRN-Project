using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Features.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace DRN.Framework.Hosting.Identity;

/// <summary>
/// Validates antiforgery tokens for email confirmation and password reset forms.
/// Use only when the emailed credential alone identifies the account to change.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, Inherited = true)]
public sealed class EmailLinkAntiforgeryAttribute : Attribute, IAsyncAuthorizationFilter, IAntiforgeryPolicy
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        var antiforgery = http.RequestServices.GetRequiredService<IAntiforgery>();
        try
        {
            if (await antiforgery.IsRequestValidAsync(http)) return;

            if (HttpMethods.IsPost(http.Request.Method) && http.User.Identity?.IsAuthenticated == true)
            {
                // A cross-site GET can omit the Strict sign-in cookie that returns on POST.
                // Check the same cookie and form token as anonymous without changing the request principal.
                var features = new FeatureCollection(http.Features);
                features.Set<IHttpAuthenticationFeature>(new HttpAuthenticationFeature());
                if (await antiforgery.IsRequestValidAsync(new DefaultHttpContext(features))) return;
            }
        }
        catch (AntiforgeryValidationException)
        {
            // A malformed form can fail before token validation. Reject it without a second read.
        }

        context.Result = new AntiforgeryValidationFailedResult();
    }
}
