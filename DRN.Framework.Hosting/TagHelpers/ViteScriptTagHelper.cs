using DRN.Framework.Hosting.Extensions;
using DRN.Framework.Hosting.Utils.Vite;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace DRN.Framework.Hosting.TagHelpers;

[HtmlTargetElement("script")]
public class ViteScriptTagHelper(IViteManifest viteManifest) : TagHelper
{
    private const string SrcAttributeName = "src";
    private const string IntegrityAttributeName = "integrity";

    public override int Order => int.MinValue; // Lower numbers execute first

    [HtmlAttributeName(SrcAttributeName)]
    public string? Src { get; set; }

    [ViewContext, HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = null!;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (Src == null)
            return;

        if (AssetUrlTagHelper.IsOptedOut(context) || ViteManifest.GetSourceEntryName(Src) is not { } entryName)
        {
            output.Attributes.Insert(0, new TagHelperAttribute(SrcAttributeName, Src));
            return;
        }

        var manifestItem = viteManifest.GetManifestItem(entryName);
        if (manifestItem == null)
        {
            output.TagName = null;
            output.Content.SetHtmlContent("<!-- Vite entry '").Append(Src).AppendHtml("' not found -->");
            return;
        }

        var path = ViewContext.HttpContext.Request.ApplicationUrl(manifestItem.BrowserPath);
        output.Attributes.Insert(0, new TagHelperAttribute(SrcAttributeName, path));
        output.Attributes.SetAttribute(IntegrityAttributeName, manifestItem.Integrity);
    }
}
