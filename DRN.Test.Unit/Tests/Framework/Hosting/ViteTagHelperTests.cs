using System.Text.Encodings.Web;
using DRN.Framework.Hosting;
using DRN.Framework.Hosting.TagHelpers;
using DRN.Framework.Hosting.Utils.Vite;
using DRN.Framework.Hosting.Utils.Vite.Models;
using Microsoft.AspNetCore.Mvc.Razor.TagHelpers;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Sample.Hosted.Helpers;

namespace DRN.Test.Unit.Tests.Framework.Hosting;

public class ViteTagHelperTests
{
    [Theory]
    [DataInlineUnit("", false, "/app/app.abc123.css")]
    [DataInlineUnit("/", false, "/app/app.abc123.css")]
    [DataInlineUnit("/api", true, "/api/app/app.abc123.css.br")]
    [DataInlineUnit("/api/", false, "/api/app/app.abc123.css")]
    [DataInlineUnit("/gateway/api", true, "/gateway/api/app/app.abc123.css.br")]
    public void Links_Should_Respect_PathBase_And_Preserve_Integrity(string pathBase, bool hasBrotli, string expected)
    {
        const string source = "buildwww/app/css/app.css";
        var item = CreateItem("app.abc123.css", source, hasBrotli);
        var manifest = Substitute.For<IViteManifest>();
        manifest.GetManifestItem(source).Returns(item);
        var viewContext = CreateViewContext(pathBase);

        foreach (var rel in new[] { "stylesheet", "preload" })
        {
            var output = CreateOutput("link");
            output.Attributes.Add("rel", rel);
            output.Attributes.Add("integrity", "sha256-stale");
            output.Attributes.Add("INTEGRITY", "sha256-duplicate");
            var helper = new ViteLinkTagHelper(manifest) { Href = source, ViewContext = viewContext };

            helper.Process(CreateContext(), output);
            ResolveApplicationUrls(viewContext, output);

            output.Attributes["href"].Value.Should().Be(expected);
            output.Attributes.Count(attribute => attribute.Name.Equals("integrity", StringComparison.OrdinalIgnoreCase)).Should().Be(1);
            output.Attributes["integrity"].Value.Should().Be(item.Integrity);
            output.Attributes["rel"].Value.Should().Be(rel);
            output.Attributes.Count(attribute => attribute.Name == "href").Should().Be(1);
        }
        item.Path.Should().Be("/app/app.abc123.css");
    }

    [Theory]
    [DataInlineUnit("", false, "/app/app.abc123.js")]
    [DataInlineUnit("/api", true, "/api/app/app.abc123.js.br")]
    [DataInlineUnit("/api/", false, "/api/app/app.abc123.js")]
    public void Scripts_Should_Resolve_Per_Request_Without_Changing_Shared_Manifest(string pathBase, bool hasBrotli, string expected)
    {
        const string source = "buildwww/app/js/app.js";
        var item = CreateItem("app.abc123.js", source, hasBrotli);
        var manifest = Substitute.For<IViteManifest>();
        manifest.GetManifestItem(source).Returns(item);
        var viewContext = CreateViewContext(pathBase);
        var helper = new ViteScriptTagHelper(manifest) { Src = source, ViewContext = viewContext };
        var output = CreateOutput("script");
        output.Attributes.Add("integrity", "sha256-stale");
        output.Attributes.Add("INTEGRITY", "sha256-duplicate");

        helper.Process(CreateContext(), output);
        ResolveApplicationUrls(viewContext, output);

        output.Attributes["src"].Value.Should().Be(expected);
        output.Attributes.Count(attribute => attribute.Name.Equals("integrity", StringComparison.OrdinalIgnoreCase)).Should().Be(1);
        output.Attributes["integrity"].Value.Should().Be(item.Integrity);
        output.Attributes.Count(attribute => attribute.Name == "src").Should().Be(1);

        var preload = CreateOutput("link");
        preload.Attributes.Add("rel", "modulepreload");
        new ViteLinkTagHelper(manifest) { Href = source, ViewContext = viewContext }.Process(CreateContext(), preload);
        ResolveApplicationUrls(viewContext, preload);
        preload.Attributes["href"].Value.Should().Be(expected);
        preload.Attributes["integrity"].Value.Should().Be(item.Integrity);
        preload.Attributes["rel"].Value.Should().Be("modulepreload");

        viewContext.HttpContext.Request.PathBase = "/other";
        var otherOutput = CreateOutput("script");
        helper.Process(CreateContext(), otherOutput);
        otherOutput.Attributes["src"].Value.Should().Be("/other" + item.BrowserPath);
        item.Path.Should().Be("/app/app.abc123.js");
    }

    [Theory]
    [DataInlineUnit("/", "buildwww/app/js/app.js?worker", "/app/")]
    [DataInlineUnit("~/", "buildwww/app/js/app.js?worker", "/app/")]
    [DataInlineUnit("/", "node_modules/package/app.js", "~/app/")]
    [DataInlineUnit("~/", "node_modules/package/app.js", "~/app/")]
    public void Application_Paths_Should_Resolve_The_Manifest_Entry_And_Apply_PathBase_Once(
        string prefix, string entryName, string outputDir)
    {
        var item = CreateItem("app.abc123.js", entryName, true, outputDir);
        var manifest = Substitute.For<IViteManifest>();
        manifest.GetManifestItem(entryName).Returns(item);
        var view = CreateViewContext("/gateway/api");
        var source = prefix + entryName;
        var script = CreateOutput("script");
        var preload = CreateOutput("link");
        preload.Attributes.Add("rel", "modulepreload");

        new ViteScriptTagHelper(manifest) { Src = source, ViewContext = view }.Process(CreateContext(), script);
        new ViteLinkTagHelper(manifest) { Href = source, ViewContext = view }.Process(CreateContext(), preload);
        ResolveApplicationUrls(view, script);
        ResolveApplicationUrls(view, preload);

        script.Attributes["src"].Value.Should().Be("/gateway/api/app/app.abc123.js.br");
        preload.Attributes["href"].Value.Should().Be("/gateway/api/app/app.abc123.js.br");
        script.Attributes["integrity"].Value.Should().Be(item.Integrity);
        preload.Attributes["integrity"].Value.Should().Be(item.Integrity);
    }

    [Theory]
    [DataInlineUnit("/buildwww/missing.js?mode=module&v=1")]
    [DataInlineUnit("~/buildwww/missing.js?mode=module&v=1")]
    public void Missing_Entries_Should_Encode_The_Original_Source_In_The_Comment(string source)
    {
        var manifest = Substitute.For<IViteManifest>();
        var script = CreateOutput("script");
        var link = CreateOutput("link");

        new ViteScriptTagHelper(manifest) { Src = source }.Process(CreateContext(), script);
        new ViteLinkTagHelper(manifest) { Href = source }.Process(CreateContext(), link);

        foreach (var output in new[] { script, link })
        {
            output.TagName.Should().BeNull();
            output.Content.GetContent().Should().Be($"<!-- Vite entry '{HtmlEncoder.Default.Encode(source)}' not found -->");
        }
    }

    [Theory]
    [DataInlineUnit("/apiary/app.js", "/api/apiary/app.js")]
    [DataInlineUnit("/api/assets/app.js", "/api/assets/app.js")]
    [DataInlineUnit("~/api/assets/app.js", "/api/api/assets/app.js")]
    public void Static_Scripts_And_Links_Should_Resolve_After_Vite_Passthrough(string path, string expected)
    {
        var manifest = Substitute.For<IViteManifest>();
        var view = CreateViewContext("/api/");
        var link = CreateOutput("link");
        var script = CreateOutput("script");

        new ViteLinkTagHelper(manifest) { Href = path, ViewContext = view }.Process(CreateContext(), link);
        new ViteScriptTagHelper(manifest) { Src = path, ViewContext = view }.Process(CreateContext(), script);
        ResolveApplicationUrls(view, link);
        ResolveApplicationUrls(view, script);

        link.Attributes["href"].Value.Should().Be(expected);
        script.Attributes["src"].Value.Should().Be(expected);
        manifest.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("/buildwww/app.js")]
    [DataInlineUnit("/node_modules/package/app.js")]
    [DataInlineUnit("/assets/logo.svg")]
    public void Opted_Out_Scripts_And_Links_Should_Keep_Origin_Root_Urls(string path)
    {
        var manifest = Substitute.For<IViteManifest>();
        var view = CreateViewContext("/api");
        var context = new TagHelperContext([new TagHelperAttribute("drn-asset", false)], new Dictionary<object, object>(), "assets");
        var link = CreateOutput("link");
        var script = CreateOutput("script");

        new ViteLinkTagHelper(manifest) { Href = path, ViewContext = view }.Process(context, link);
        new ViteScriptTagHelper(manifest) { Src = path, ViewContext = view }.Process(context, script);
        ResolveApplicationUrls(view, link, enabled: false);
        ResolveApplicationUrls(view, script, enabled: false);

        link.Attributes["href"].Value.Should().Be(path);
        script.Attributes["src"].Value.Should().Be(path);
        manifest.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("https://cdn.example.com/app.js?v=1#asset")]
    [DataInlineUnit("//cdn.example.com/app.js")]
    [DataInlineUnit("//buildwww/app.js")]
    [DataInlineUnit("/api/buildwww/app.js")]
    [DataInlineUnit("/api/app/app.js")]
    [DataInlineUnit("relative/app.js")]
    [DataInlineUnit("data:text/javascript,void(0)")]
    public void Resolved_And_External_Non_Vite_Urls_Should_Remain_Unchanged(string url)
    {
        var manifest = Substitute.For<IViteManifest>();
        foreach (var pathBase in new[] { "", "/api" })
        {
            var viewContext = CreateViewContext(pathBase);
            var link = CreateOutput("link");
            var script = CreateOutput("script");
            link.Attributes.Add("integrity", "sha256-existing");
            script.Attributes.Add("integrity", "sha256-existing");

            new ViteLinkTagHelper(manifest) { Href = url, ViewContext = viewContext }.Process(CreateContext(), link);
            new ViteScriptTagHelper(manifest) { Src = url, ViewContext = viewContext }.Process(CreateContext(), script);
            ResolveApplicationUrls(viewContext, link);
            ResolveApplicationUrls(viewContext, script);

            link.Attributes["href"].Value.Should().Be(url);
            script.Attributes["src"].Value.Should().Be(url);
            link.Attributes["integrity"].Value.Should().Be("sha256-existing");
            script.Attributes["integrity"].Value.Should().Be("sha256-existing");
        }
        manifest.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("", "/images/100.jpeg")]
    [DataInlineUnit("/api", "/api/images/100.jpeg")]
    [DataInlineUnit("/gateway/api", "/gateway/api/images/100.jpeg")]
    [DataInlineUnit("/images", "/images/images/100.jpeg")]
    public void Configured_Favicon_Should_Resolve_Once_With_Either_Prefix(string pathBase, string expected)
    {
        var manifest = Substitute.For<IViteManifest>();
        var viewContext = CreateViewContext(pathBase);
        var pages = new DrnPageOptions { FaviconUrl = Get.Page.Asset.FaviconUrl };
        foreach (var href in new[] { Get.Page.Asset.FaviconUrl, "~/images/100.jpeg" })
        {
            var output = CreateOutput("link");
            output.Attributes.Add("rel", "icon");

            new ViteLinkTagHelper(manifest) { Href = href, ViewContext = viewContext }.Process(CreateContext(), output);
            ResolveApplicationUrls(viewContext, output, pages);

            output.Attributes["href"].Value.Should().Be(expected);
            output.Attributes.ContainsName("integrity").Should().BeFalse();
        }
        manifest.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit("/buildwww/icon.svg")]
    [DataInlineUnit("~/buildwww/icon.svg")]
    public void Rooted_Icon_Links_Should_Bypass_Manifest_Lookup(string href)
    {
        var pages = new DrnPageOptions { FaviconUrl = href };
        var manifest = Substitute.For<IViteManifest>();
        var view = CreateViewContext("/gateway");
        var output = CreateOutput("link");
        output.Attributes.Add("rel", "icon");

        new ViteLinkTagHelper(manifest) { Href = href, ViewContext = view }.Process(CreateContext(), output);
        ResolveApplicationUrls(view, output, pages);

        output.Attributes["href"].Value.Should().Be("/gateway/buildwww/icon.svg");
        manifest.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [DataInlineUnit(null, "/images/100.jpeg", "/api/images/100.jpeg")]
    [DataInlineUnit("/images/100.jpeg", "/images/other.jpeg", "/api/images/other.jpeg")]
    [DataInlineUnit("~/images/100.jpeg", "/api/images/100.jpeg", "/api/images/100.jpeg")]
    [DataInlineUnit("/images/100.jpeg", "https://cdn.example.com/icon.svg", "https://cdn.example.com/icon.svg")]
    public void Icon_Links_Should_Use_The_Default_Asset_Rules(string? configuredIcon, string href, string expected)
    {
        var pages = new DrnPageOptions { FaviconUrl = configuredIcon };
        var output = CreateOutput("link");
        output.Attributes.Add("rel", "icon");
        output.Attributes.Add("href", href);

        ResolveApplicationUrls(CreateViewContext("/api"), output, pages);

        output.Attributes["href"].Value.Should().Be(expected);
    }

    private static ViteManifestItem CreateItem(string file, string source, bool hasBrotli, string outputDir = "/app/") =>
        new(file, source, outputDir, "1NVXzfSuJNRNtBDa7nGdcQMIPCr0f7f4i5zoLNzdJ/c=", brotliOnly: false, hasBrotli);

    private static ViewContext CreateViewContext(string pathBase)
    {
        var context = new ViewContext { HttpContext = new DefaultHttpContext(), RouteData = new RouteData() };
        context.HttpContext.Request.PathBase = pathBase;
        context.HttpContext.Request.Path = "/nested/page";
        return context;
    }

    private static void ResolveApplicationUrls(ViewContext viewContext, TagHelperOutput output, DrnPageOptions? pages = null, bool enabled = true)
    {
        new AssetUrlTagHelper(Options.Create(pages ?? new DrnPageOptions())) { ViewContext = viewContext, Enabled = enabled }
            .Process(CreateContext(), output);
        new ApplicationUrlTagHelper(new UrlHelperFactory(), HtmlEncoder.Default) { ViewContext = viewContext }
            .Process(CreateContext(), output);
        new UrlResolutionTagHelper(new UrlHelperFactory(), HtmlEncoder.Default) { ViewContext = viewContext }
            .Process(CreateContext(), output);
    }

    private static TagHelperContext CreateContext() => new([], new Dictionary<object, object>(), "vite");

    private static TagHelperOutput CreateOutput(string tagName) => new(tagName, [],
        (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
}
