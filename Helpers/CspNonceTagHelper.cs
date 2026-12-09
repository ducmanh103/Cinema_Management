using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace CinemaManagement.Helpers
{
    /// <summary>
    /// Tự động gắn thuộc tính nonce theo từng HTTP request vào thẻ &lt;script&gt; khớp với Content-Security-Policy.
    /// </summary>
    [HtmlTargetElement("script")]
    public class CspNonceTagHelper : TagHelper
    {
        [ViewContext]
        [HtmlAttributeNotBound]
        public ViewContext? ViewContext { get; set; }

        public override void Process(TagHelperContext context, TagHelperOutput output)
        {
            var nonce = ViewContext?.HttpContext?.Items["CspNonce"] as string;
            if (!string.IsNullOrEmpty(nonce) && !output.Attributes.ContainsName("nonce"))
            {
                output.Attributes.SetAttribute("nonce", nonce);
            }
        }
    }
}
