using OverlayApp.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace OverlayApp.Services
{
    internal static class VocabularyCard
    {
        internal const string ModelName = "VNTextMiner Vocabulary";
        internal static readonly string[] FieldNames = { "Expression", "Reading", "Meaning", "Dialogue", "Scene", "Source" };

        internal const string Front = """
            <main class="vn-card vn-front" lang="ja">
              <div class="vn-word">{{Expression}}</div>
            </main>
            """;

        internal const string Back = """
            <main class="vn-card" id="answer">
              <header lang="ja">
                <div class="vn-word">{{Expression}}</div>
                {{#Reading}}<div class="vn-reading">{{Reading}}</div>{{/Reading}}
              </header>
              {{#Meaning}}<div class="vn-meaning">{{Meaning}}</div>{{/Meaning}}
              {{#Dialogue}}<section class="vn-dialogue" lang="ja">{{Dialogue}}</section>{{/Dialogue}}
              {{#Scene}}<figure class="vn-scene">{{Scene}}</figure>{{/Scene}}
              {{#Source}}<div class="vn-source">{{Source}}</div>{{/Source}}
            </main>
            """;

        internal const string Css = """
            .card {
              margin: 0; padding: 18px 14px; box-sizing: border-box;
              background: #edf2f8; color: #1d2b42; text-align: center;
              font-family: system-ui, "Segoe UI", sans-serif;
            }
            .vn-card {
              max-width: 660px; margin: auto; padding: 22px; box-sizing: border-box;
              text-align: left; background: #ffffff; border: 1px solid #cbd7e7; border-radius: 14px;
              overflow-wrap: anywhere;
            }
            .vn-front { text-align: center; padding: 32px 18px; }
            .vn-word, .vn-reading, .vn-dialogue { font-family: "Yu Gothic UI", "Hiragino Sans", Meiryo, sans-serif; }
            .vn-word { font-size: clamp(31px, 8vw, 50px); font-weight: 700; line-height: 1.2; }
            .vn-reading { margin-top: 6px; color: #285b9a; font-size: 19px; }
            .vn-meaning { margin: 17px 0; font-size: 17px; line-height: 1.55; }
            .vn-dialogue { margin: 16px 0 12px; padding: 12px; background: #edf3fd; border-radius: 8px; font-size: 19px; line-height: 1.65; }
            .vn-dialogue b { color: #1e559b; }
            .vn-scene { margin: 12px 0 0; }
            .vn-scene img { display: block; margin: 0 auto; max-width: 100%; max-height: 38vh; width: auto; height: auto; object-fit: contain; border-radius: 6px; }
            .vn-source { margin: 10px 0 0; color: #506583; font-size: 12px; }
            .card.nightMode, .nightMode .card, .card.night_mode, .night_mode .card { background: #111824; color: #edf3fc; }
            .nightMode .vn-card, .night_mode .vn-card { background: #1b2638; border-color: #3a4c6b; }
            .nightMode .vn-dialogue, .night_mode .vn-dialogue { background: #26374f; }
            .nightMode .vn-reading, .night_mode .vn-reading, .nightMode .vn-dialogue b, .night_mode .vn-dialogue b { color: #adcfff; }
            .nightMode .vn-source, .night_mode .vn-source { color: #bacce5; }
            """;

        internal static string BriefMeaning(IEnumerable<Sense> senses) =>
            string.Join("; ", senses.SelectMany(sense => sense.Glossaries)
                .SelectMany(gloss => gloss.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                .Distinct(StringComparer.Ordinal).Take(3));

        internal static Dictionary<string, string> Fields(DictionaryEntry entry, string meaning, string dialogue, string source) => new()
        {
            ["Expression"] = Encode(entry.Headword),
            ["Reading"] = Encode(entry.Reading),
            ["Meaning"] = Encode(meaning.Trim()),
            ["Dialogue"] = dialogue,
            ["Scene"] = "",
            ["Source"] = Encode(source.StartsWith("OCR · ", StringComparison.Ordinal) ? source[6..] : source)
        };

        internal static string Encode(string text) => WebUtility.HtmlEncode(text)
            .Replace("\r\n", "<br>").Replace("\r", "<br>").Replace("\n", "<br>");
    }
}
