// This file is licensed to you under the MIT license.

using System.Text.Encodings.Web;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Extensions;
using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.Identity.Services;

public interface IIdentityConfirmationService
{
    Task SendConfirmationEmailAsync<TUser>(TUser user, UserManager<TUser> userManager,
        HttpContext context, ApiEndpoint emailEndpoint, string email, bool isChange = false)
        where TUser : class;
}

[Scoped<IIdentityConfirmationService>]
public class IdentityConfirmationService(IServiceProvider serviceProvider, LinkGenerator linkGenerator) : IIdentityConfirmationService
{
    public async Task SendConfirmationEmailAsync<TUser>(TUser user, UserManager<TUser> userManager, HttpContext context, ApiEndpoint emailEndpoint,
        string email, bool isChange = false)
        where TUser : class
    {
        var emailSender = serviceProvider.GetRequiredService<IEmailSender<TUser>>();

        var token = isChange
            ? await userManager.GenerateChangeEmailTokenAsync(user, email)
            : await userManager.GenerateEmailConfirmationTokenAsync(user);

        var userId = await userManager.GetUserIdAsync(user);
        var routeValues = new RouteValueDictionary
        {
            ["userId"] = userId,
            ["code"] = IdentityApiHelper.EncodeToken(token),
        };

        if (isChange)
            routeValues.Add("changedEmail", email);

        var formPage = serviceProvider.GetService<IOptions<DrnPageOptions>>()?.Value.Confirmation.FormPage;
        string confirmEmailUrl;
        if (formPage != null)
            confirmEmailUrl = linkGenerator.GetUriByPage(context, formPage, values: routeValues)
                ?? throw ExceptionFor.Configuration($"Map the confirmation page '{formPage}'.");
        else if (emailEndpoint.ActionDescriptor is { Length: > 0 })
            confirmEmailUrl = linkGenerator.GetUriByEndpoint(context, emailEndpoint, routeValues);
        else
            confirmEmailUrl = linkGenerator.GetUriByRouteValues(context, emailEndpoint.EndpointName, routeValues)
                ?? throw ExceptionFor.Configuration($"Map a confirmation route named '{emailEndpoint.EndpointName}'.");

        var encodedLink = HtmlEncoder.Default.Encode(confirmEmailUrl);
        await IdentityEmailDelivery.SendAsync(context, () => emailSender.SendConfirmationLinkAsync(user, email, encodedLink));
    }
}
