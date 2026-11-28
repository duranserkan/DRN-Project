using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace DRN.Framework.Hosting.Controllers;

internal sealed class ClientErrorRequestSizeConvention(int maxRequestBodyBytes) : IApplicationModelConvention
{
    public void Apply(ApplicationModel application)
    {
        foreach (var action in application.Controllers.SelectMany(controller => controller.Actions))
        {
            var method = action.ActionMethod;
            if (method.Name != nameof(ClientErrorControllerBase.Report) ||
                method.GetBaseDefinition().DeclaringType != typeof(ClientErrorControllerBase) ||
                action.Attributes.OfType<IRequestSizeLimitMetadata>().Any())
                continue;

            var limit = new RequestSizeLimitAttribute(maxRequestBodyBytes);
            // Routing reads endpoint metadata, and MVC also applies the native request-size filter.
            action.Filters.Add(limit);
            foreach (var selector in action.Selectors)
                selector.EndpointMetadata.Add(limit);
        }
    }
}
