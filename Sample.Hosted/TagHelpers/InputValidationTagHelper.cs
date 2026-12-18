using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace Sample.Hosted.TagHelpers;

[HtmlTargetElement("input", Attributes = "asp-for,aria-describedby")]
public sealed class InputValidationTagHelper : TagHelper
{
    [HtmlAttributeName("asp-for")]
    public ModelExpression For { get; set; } = null!;

    [HtmlAttributeName("asp-validation-also-for")]
    public ModelExpression? AlsoFor { get; set; }

    [ViewContext, HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = null!;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (output.Attributes.ContainsName("aria-invalid"))
            return;

        var invalid = HasErrors(For) || (AlsoFor != null && HasErrors(AlsoFor));
        output.Attributes.SetAttribute("aria-invalid", invalid ? "true" : "false");
    }

    private bool HasErrors(ModelExpression field)
    {
        var viewData = ViewContext.ViewData;
        var name = viewData.TemplateInfo.GetFullHtmlFieldName(field.Name);
        return viewData.ModelState[name]?.Errors.Count > 0;
    }
}
