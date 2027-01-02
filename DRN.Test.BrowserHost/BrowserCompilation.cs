using DRN.Framework.Hosting.Middlewares.ExceptionHandler;
using DRN.Framework.Hosting.Middlewares.ExceptionHandler.Utils;
using DRN.Test.Utils.Hosting;
using Microsoft.AspNetCore.Http;

namespace DRN.Test.BrowserHost;

internal static class BrowserCompilation
{
    internal static async Task<string> RenderAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        http.Request.Path = "/compilation";
        http.Items["NETESCAPADES_NONCE"] = Guid.NewGuid().ToString("N");
        var failure = new TestCompilationException();
        var model = await http.RequestServices.GetRequiredService<IExceptionUtils>().CreateErrorPageModelAsync(http, failure);
        var result = await http.RequestServices.GetRequiredService<IExceptionPageContentProvider>()
            .CreateErrorContentResult(http, failure, model);
        return result.Content;
    }
}
