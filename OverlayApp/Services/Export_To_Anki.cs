using OverlayApp.Models;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

namespace OverlayApp.Services
{
    public static class Export_To_Anki
    {
        public static string GenerateGlossaryHtml(IEnumerable<Sense> senses)
        {
            var html = new StringBuilder();
            foreach (var sense in senses.Where(s => s.Glossaries.Count > 0))
            {
                html.Append("<li>");
                if (sense.PoSTags.Count > 0)
                    html.Append("<small>").Append(WebUtility.HtmlEncode(string.Join(", ", sense.PoSTags))).Append("</small> ");
                html.Append(string.Join("; ", sense.Glossaries.Select(WebUtility.HtmlEncode)));
                var example = sense.Examples.FirstOrDefault();
                if (example != null)
                {
                    html.Append("<ul><li>").Append(WebUtility.HtmlEncode(example.Japanese));
                    if (!string.IsNullOrWhiteSpace(example.English))
                        html.Append("<br><small>").Append(WebUtility.HtmlEncode(example.English)).Append("</small>");
                    html.Append("</li></ul>");
                }
                html.Append("</li>");
            }
            return html.Length == 0 ? "" : "<ol>" + html + "</ol>";
        }
    }
}
