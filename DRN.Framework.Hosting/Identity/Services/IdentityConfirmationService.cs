// This file is licensed to you under the MIT license.

using System.Text;
using System.Text.Encodings.Web;
using DRN.Framework.Hosting.Endpoints;
using DRN.Framework.Hosting.Extensions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;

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

        var code = isChange
            ? await userManager.GenerateChangeEmailTokenAsync(user, email)
            : await userManager.GenerateEmailConfirmationTokenAsync(user);
        code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(code));

        var userId = await userManager.GetUserIdAsync(user);
        var routeValues = new RouteValueDictionary
        {
            ["userId"] = userId,
            ["code"] = code,
        };

        if (isChange) // This is validated by the /confirmEmail endpoint on change.
            routeValues.Add("changedEmail", email);

        var confirmEmailUrl = emailEndpoint.ActionDescriptor is { Length: > 0 }
            ? linkGenerator.GetUriByEndpoint(context, emailEndpoint, routeValues)
            : linkGenerator.GetUriByRouteValues(context, emailEndpoint.EndpointName, routeValues)
              ?? throw new InvalidOperationException($"Map a confirmation route named '{emailEndpoint.EndpointName}'.");

        var encodedLink = HtmlEncoder.Default.Encode(confirmEmailUrl);
        await IdentityEmailDelivery.SendAsync(context, () => emailSender.SendConfirmationLinkAsync(user, email, encodedLink));
    }
}
