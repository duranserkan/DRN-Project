using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity;

internal sealed class IdentityMessageSender<TUser>(IEmailSender transport, IServiceProvider services, IOptions<IdentityConfirmationOptions> options)
    : IEmailSender<TUser> where TUser : class
{
    public async Task SendConfirmationLinkAsync(TUser user, string email, string confirmationLink)
    {
        var http = services.GetRequiredService<IHttpContextAccessor>().HttpContext ?? new DefaultHttpContext { RequestServices = services };
        var action = new ActionContext(http, http.GetRouteData(), new ActionDescriptor());
        var view = services.GetRequiredService<IRazorViewEngine>()
            .GetView(null, "/Areas/Identity/Pages/Shared/_ConfirmationEmail.cshtml", isMainPage: false).View
            ?? throw new InvalidOperationException("The confirmation email template could not be found.");
        // Identity supplies an HTML-encoded URL. Give Razor the URL itself so it encodes the attribute once.
        var data = new ViewDataDictionary<string>(services.GetRequiredService<IModelMetadataProvider>(), action.ModelState)
            { Model = WebUtility.HtmlDecode(confirmationLink) };
        using var writer = new StringWriter();
        var tempData = services.GetRequiredService<ITempDataDictionaryFactory>().GetTempData(http);
        await view.RenderAsync(new ViewContext(action, view, data, tempData, writer, new HtmlHelperOptions()));
        await transport.SendEmailAsync(email, options.Value.Subject, writer.ToString());
    }

    public Task SendPasswordResetLinkAsync(TUser user, string email, string resetLink) =>
        transport.SendEmailAsync(email, "Reset your password",
            $"Please reset your password by <a href='{resetLink}'>clicking here</a>. If you didn't request a password reset, you can ignore this email.");

    public Task SendPasswordResetCodeAsync(TUser user, string email, string resetCode) =>
        transport.SendEmailAsync(email, "Reset your password",
            $"Please reset your password using the following code: {resetCode}. If you didn't request a password reset, you can ignore this email.");
}
