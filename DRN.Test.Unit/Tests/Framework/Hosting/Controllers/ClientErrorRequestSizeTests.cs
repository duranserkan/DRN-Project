using DRN.Framework.Hosting;
using DRN.Framework.Hosting.Controllers;
using DRN.Framework.Hosting.DrnProgram;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Sample.Hosted.Controllers.Diagnostics;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Controllers;

public class ClientErrorRequestSizeTests
{
    [Theory]
    [DataInlineUnit(null, 3600)]
    [DataInlineUnit(7200, 7200)]
    public void Report_Should_Expose_The_Configured_Request_Size_Limit(int? configuredLimit, int expectedLimit)
    {
        using var settings = configuredLimit is int bytes
            ? SettingsProvider.Development(new { DrnAppFeatures = new DrnAppFeatures { ClientErrorMaxRequestBodyBytes = bytes } })
            : SettingsProvider.Development();
        var services = new ServiceCollection();
        services.AddSingleton(settings.Configuration);
        services.AddSingleton(settings.Features);
        services.AddDrnHosting(new DrnProgramSwaggerOptions { AddSwagger = false }, settings.Configuration);
        services.AddControllers().ConfigureApplicationPartManager(manager =>
        {
            manager.ApplicationParts.Clear();
            manager.ApplicationParts.Add(new AssemblyPart(typeof(ClientErrorController).Assembly));
        });
        using var provider = services.BuildServiceProvider();

        var report = provider.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items
            .OfType<ControllerActionDescriptor>().Should().ContainSingle(action =>
                action.ControllerTypeInfo.AsType() == typeof(ClientErrorController) &&
                action.MethodInfo.Name == nameof(ClientErrorControllerBase.Report)).Which;

        var metadata = report.EndpointMetadata.OfType<IRequestSizeLimitMetadata>().Should().ContainSingle().Which;
        metadata.MaxRequestBodySize.Should().Be(expectedLimit);
        report.FilterDescriptors.Should().ContainSingle(descriptor => ReferenceEquals(descriptor.Filter, metadata));
    }
}
