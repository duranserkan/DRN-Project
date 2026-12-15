// This file is licensed to you under the MIT license.

using System.Text.Encodings.Web;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Extensions;
using DRN.Framework.SharedKernel;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;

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

        if (isChange) // This is validated by the /confirmEmail endpoint on change.
            routeValues.Add("changedEmail", email);

        var confirmEmailUrl = emailEndpoint.ActionDescriptor is { Length: > 0 }
            ? linkGenerator.GetUriByEndpoint(context, emailEndpoint, routeValues)
            : linkGenerator.GetUriByRouteValues(context, emailEndpoint.EndpointName, routeValues)
              ?? throw ExceptionFor.Configuration($"Map a confirmation route named '{emailEndpoint.EndpointName}'.");

        var encodedLink = HtmlEncoder.Default.Encode(confirmEmailUrl);
        await IdentityEmailDelivery.SendAsync(context, () => emailSender.SendConfirmationLinkAsync(user, email, encodedLink));
    }
}
