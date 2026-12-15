using DRN.Framework.Hosting;
using DRN.Framework.Hosting.DrnProgram;
using Microsoft.AspNetCore.Builder;
using Swashbuckle.AspNetCore.SwaggerGen;
using Swashbuckle.AspNetCore.SwaggerUI;

namespace DRN.Test.Unit.Tests.Framework.Hosting.DrnProgram;

public class SwaggerUiOptionsTests
{
    [Fact]
    public void Missing_OpenApi_Document_Route_Should_Report_A_Configuration_Error()
    {
        var services = new ServiceCollection().AddLogging().AddRouting();
        using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };

        Action resolve = () => OpenApiDocumentEndpoints.GetDocumentUrl(http, new DrnProgramSwaggerOptions());

        resolve.Should().ThrowExactly<ConfigurationException>().WithMessage("*configured OpenAPI document URL*");
    }

    [Theory]
    [DataInlineUnit(true)]
    [DataInlineUnit(false)]
    public void Metadata_Should_Run_Once_Before_UI_And_Document_Configuration(bool generatorFirst)
    {
        var calls = 0;
        var options = new DrnProgramSwaggerOptions
        {
            ConfigureOpenApiInfo = info =>
            {
                calls++;
                info.Title = "Configured API";
                info.Version = "v2";
            }
        };
        var generator = new SwaggerGenOptions();
        if (generatorFirst) options.ConfigureSwaggerGenOptions(generator);
        var ui = new SwaggerUIOptions();
        var defaultCacheLifetime = ui.CacheLifetime;
        options.ConfigureSwaggerUI(ui);
        if (!generatorFirst) options.ConfigureSwaggerGenOptions(generator);

        calls.Should().Be(1);
        ui.DocumentTitle.Should().Be("Configured API (v2)");
        ui.CacheLifetime.Should().Be(defaultCacheLifetime);
        generator.SwaggerGeneratorOptions.SwaggerDocs["v2"].Title.Should().Be("Configured API");
    }

    [Theory]
    [DataInlineUnit("/images/icon.svg")]
    [DataInlineUnit("~/images/icon.svg")]
    public void UI_Should_Preserve_The_Explicit_Document_Url_And_Resolve_The_Favicon_Under_Nested_Routes(string faviconUrl)
    {
        var calls = 0;
        var options = new DrnProgramSwaggerOptions
        {
            Title = "API title",
            ConfigureSwaggerUIOptionsAction = ui =>
            {
                calls++;
                ui.DocumentTitle.Should().Be("API title");
                ui.CacheLifetime.Should().Be(new SwaggerUIOptions().CacheLifetime);
                ui.DocumentTitle = "Custom title";
                ui.CacheLifetime = TimeSpan.FromMinutes(5);
                ui.SwaggerEndpoint("../custom.json", "Custom");
                ui.RoutePrefix = "docs/swagger";
                ui.HeadContent = "<meta name=\"custom\" content=\"preserved\">";
            }
        };
        var ui = new SwaggerUIOptions();
        var pages = new DrnPageOptions { FaviconUrl = faviconUrl };
        options.ConfigureSwaggerUI(ui, pages);

        pages.FaviconUrl.Should().Be("/images/icon.svg");
        OpenApiDocumentEndpoints.ConfigureSwaggerDocumentUrl(ui, options).Should().BeFalse();
        calls.Should().Be(1);
        ui.DocumentTitle.Should().Be("Custom title");
        ui.CacheLifetime.Should().Be(TimeSpan.FromMinutes(5));
        ui.ConfigObject.Urls.Should().ContainSingle().Which.Url.Should().Be("../custom.json");
        ui.HeadContent.Should().Be("<meta name=\"custom\" content=\"preserved\"><link rel=\"icon\" href=\"../../images/icon.svg\">");
    }

    [Theory]
    [DataInlineUnit("~")]
    [DataInlineUnit("~/")]
    [DataInlineUnit("~~/images/icon.svg")]
    [DataInlineUnit("~//example.com/icon.svg")]
    [DataInlineUnit("~/images/../icon.svg")]
    [DataInlineUnit("~/images/icon.svg?size=32")]
    [DataInlineUnit("//example.com/icon.svg")]
    [DataInlineUnit("/images/../icon.svg")]
    [DataInlineUnit("/images/icon.svg?size=32")]
    [DataInlineUnit("/images/icon.svg\" onload=\"test")]
    public void UI_Should_Reject_Invalid_Favicon_Paths_Before_Appending_Markup(string path)
    {
        var options = new DrnProgramSwaggerOptions();
        var ui = new SwaggerUIOptions();
        var originalHead = ui.HeadContent;
        var configure = () => options.ConfigureSwaggerUI(ui, new DrnPageOptions { FaviconUrl = path });

        configure.Should().Throw<ConfigurationException>().WithMessage("*FaviconUrl*");
        ui.HeadContent.Should().Be(originalHead);
    }

    [Theory]
    [DataInlineUnit("docs//swagger")]
    [DataInlineUnit("../swagger")]
    [DataInlineUnit("{route}")]
    [DataInlineUnit("swagger?x=1")]
    public void UI_Should_Reject_Invalid_Path_Segments(string prefix)
    {
        var options = new DrnProgramSwaggerOptions
        {
            ConfigureSwaggerUIOptionsAction = ui => ui.RoutePrefix = prefix
        };
        var configure = () => options.ConfigureSwaggerUI(new SwaggerUIOptions());
        configure.Should().Throw<ConfigurationException>();
    }
}
