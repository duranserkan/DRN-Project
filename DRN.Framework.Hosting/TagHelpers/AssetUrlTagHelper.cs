using System.Net;
using System.Text.Encodings.Web;
using DRN.Framework.Hosting.Extensions;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.Extensions.Options;

namespace DRN.Framework.Hosting.TagHelpers;

/// <summary>Resolves slash-prefixed assets relative to the application unless drn-asset="false".</summary>
[HtmlTargetElement("link", Attributes = "href", TagStructure = TagStructure.WithoutEndTag)]
[HtmlTargetElement("script", Attributes = "src")]
[HtmlTargetElement("img", Attributes = "src", TagStructure = TagStructure.WithoutEndTag)]
[HtmlTargetElement("audio", Attributes = "src")]
[HtmlTargetElement("video", Attributes = "src")]
[HtmlTargetElement("video", Attributes = "poster")]
[HtmlTargetElement("source", Attributes = "src", TagStructure = TagStructure.WithoutEndTag)]
[HtmlTargetElement("track", Attributes = "src", TagStructure = TagStructure.WithoutEndTag)]
public sealed class AssetUrlTagHelper(IOptions<DrnPageOptions> pageOptions) : TagHelper
{
    private const string AssetAttributeName = "drn-asset";

    [HtmlAttributeName(AssetAttributeName)]
    public bool Enabled { get; set; } = true;

    [ViewContext, HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = null!;

    // After Vite manifest lookup, before Razor resolves ~/ paths.
    public override int Order => int.MinValue + 50;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (!Enabled || output.TagName is not { } tag)
            return;

        MarkPath(tag.Equals("link", StringComparison.OrdinalIgnoreCase) ? "href" : "src");
        if (tag.Equals("video", StringComparison.OrdinalIgnoreCase))
            MarkPath("poster");

        void MarkPath(string name)
        {
            if (!output.Attributes.TryGetAttribute(name, out var attribute))
                return;

            var path = ReadPath(attribute.Value);
            if (path == null || !path.StartsWith('/') || !RedirectHttpResult.IsLocalUrl(path))
                return;

            // The configured icon is always an application path, even if its directory matches PathBase.
            if (HasPathBase(path) && !(IsIconLink(output) && path == pageOptions.Value.FaviconUrl))
                return;

            output.Attributes.SetAttribute(new TagHelperAttribute(attribute.Name, "~" + path, attribute.ValueStyle));
        }
    }

    private bool HasPathBase(string path)
    {
        var pathBase = new PathString(ViewContext.HttpContext.Request.PathBase.Value?.TrimEnd('/'));
        return pathBase.HasValue && new PathString(ApplicationUrlExtensions.GetApplicationPath(path)).StartsWithSegments(pathBase);
    }

    internal static bool IsOptedOut(TagHelperContext context) =>
        context.AllAttributes.TryGetAttribute(AssetAttributeName, out var attribute) &&
        string.Equals(attribute.Value?.ToString(), bool.FalseString, StringComparison.OrdinalIgnoreCase);

    internal static bool IsIconLink(TagHelperOutput output) =>
        string.Equals(output.TagName, "link", StringComparison.OrdinalIgnoreCase) &&
        output.Attributes.TryGetAttribute("rel", out var rel) &&
        string.Equals(rel.Value?.ToString(), "icon", StringComparison.OrdinalIgnoreCase);

    private static string? ReadPath(object? value)
    {
        if (value is not IHtmlContent content)
            return value as string;

        using var writer = new StringWriter();
        content.WriteTo(writer, HtmlEncoder.Default);
        return WebUtility.HtmlDecode(writer.ToString());
    }
}
