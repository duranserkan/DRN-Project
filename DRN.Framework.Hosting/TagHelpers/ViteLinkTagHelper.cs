using DRN.Framework.Hosting.Extensions;
using DRN.Framework.Hosting.Utils.Vite;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace DRN.Framework.Hosting.TagHelpers;

[HtmlTargetElement("link")]
public class ViteLinkTagHelper(IViteManifest viteManifest) : TagHelper
{
    private const string HrefAttributeName = "href";
    private const string IntegrityAttributeName = "integrity";

    public override int Order => int.MinValue; // Lower numbers execute first

    [HtmlAttributeName(HrefAttributeName)]
    public string? Href { get; set; }

    [ViewContext, HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = null!;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (Href == null)
            return;

        // Rooted icon paths can point to static files even under a Vite source directory.
        if (AssetUrlTagHelper.IsOptedOut(context) || ViteManifest.GetSourceEntryName(Href) is not { } entryName ||
            (entryName != Href && AssetUrlTagHelper.IsIconLink(output)))
        {
            output.Attributes.Insert(0, new TagHelperAttribute(HrefAttributeName, Href));
            return;
        }

        var manifestItem = viteManifest.GetManifestItem(entryName);
        if (manifestItem == null)
        {
            output.TagName = null;
            output.Content.SetHtmlContent("<!-- Vite entry '").Append(Href).AppendHtml("' not found -->");
            return;
        }

        var path = ViewContext.HttpContext.Request.ApplicationUrl(manifestItem.BrowserPath);
        output.Attributes.Insert(0, new TagHelperAttribute(HrefAttributeName, path));
        output.Attributes.SetAttribute(IntegrityAttributeName, manifestItem.Integrity);
    }
}
