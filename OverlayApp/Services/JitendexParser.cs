using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Newtonsoft.Json.Linq;

namespace OverlayApp.Services
{
    public sealed class JitendexParser
    {
        // Frozen brushes for thread safety
        private static readonly Brush ColorPos = GetFrozenBrush(Color.FromRgb(86, 86, 86));
        private static readonly Brush ColorMisc = GetFrozenBrush(Colors.Brown);
        private readonly Brush _text;
        private readonly double _fontSize;
        private readonly bool _showExamples;

        private JitendexParser(Brush text, double fontSize, bool showExamples)
        {
            _text = text;
            _fontSize = fontSize;
            _showExamples = showExamples;
        }

        private static Brush GetFrozenBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public static FlowDocument ParseToFlowDocument(JToken? definitionsArray, List<string>? topTags,
            Brush? text = null, double fontSize = 15, bool showExamples = true) =>
            new JitendexParser(text ?? Brushes.WhiteSmoke, fontSize, showExamples).Parse(definitionsArray, topTags);

        private FlowDocument Parse(JToken? definitionsArray, List<string>? topTags)
        {
            if (Application.Current == null) return new FlowDocument();

            var doc = new FlowDocument
            {
                PagePadding = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = _text,
                FontFamily = new FontFamily("Segoe UI, Yu Gothic UI"),
                FontSize = _fontSize
            };

            // 1. Top Tags (Badges)
            if (topTags != null && topTags.Count > 0)
            {
                var tagPara = new Paragraph();
                foreach (var tag in topTags)
                {
                    if (!string.IsNullOrEmpty(tag))
                    {
                        tagPara.Inlines.Add(CreateBadge(tag, ColorPos));
                        tagPara.Inlines.Add(new Run(" "));
                    }
                }
                doc.Blocks.Add(tagPara);
            }

            // 2. Main Content
            if (definitionsArray is JArray arr)
            {
                foreach (var item in arr)
                {
                    if (item is JObject obj && obj["type"]?.ToString() == "structured-content")
                    {
                        // This will now correctly find UL/OL lists inside DIVs
                        var blocks = ParseBlock(obj["content"]);
                        foreach (var b in blocks) doc.Blocks.Add(b);
                    }
                    else if (item.Type == JTokenType.String)
                    {
                        doc.Blocks.Add(new Paragraph(new Run("• " + item.ToString())));
                    }
                }
            }
            return doc;
        }

        private List<Block> ParseBlock(JToken? token)
        {
            var blocks = new List<Block>();
            if (token == null) return blocks;

            if (token is JArray arr)
            {
                Paragraph? labels = null;
                foreach (var child in arr)
                {
                    if (IsSenseLabel(child))
                    {
                        if (labels == null)
                        {
                            labels = new Paragraph { Margin = new Thickness(0, 0, 0, 3) };
                            blocks.Add(labels);
                        }
                        ParseInline(child, labels.Inlines);
                    }
                    else
                    {
                        labels = null;
                        blocks.AddRange(ParseBlock(child));
                    }
                }
            }
            else if (token is JObject obj)
            {
                string? tag = obj["tag"]?.ToString();
                var content = obj["content"];
                var data = obj["data"];
                string? kind = data?["content"]?.ToString();
                if (!_showExamples && kind == "example-sentence") return blocks;

                if (kind == "sense-groups")
                    blocks.AddRange(ParseBlock(content));
                else if (kind == "attribution")
                {
                    var credits = new Paragraph { Margin = new Thickness(0, 12, 0, 0), FontSize = _fontSize * 0.76 };
                    ParseInline(content, credits.Inlines);
                    if (credits.Inlines.Count > 0) blocks.Add(credits);
                }
                else if (kind == "glossary" && content != null)
                {
                    var definition = new Paragraph { Margin = new Thickness(0, 1, 0, 5) };
                    if (content is JArray glosses)
                    {
                        foreach (var gloss in glosses)
                        {
                            if (definition.Inlines.Count > 0) definition.Inlines.Add(new Run("; "));
                            ParseInline(gloss, definition.Inlines);
                        }
                    }
                    else ParseInline(content, definition.Inlines);
                    if (definition.Inlines.Count > 0) blocks.Add(definition);
                }
                else if (tag == "ul" || tag == "ol")
                {
                    var list = new List();
                    list.MarkerStyle = tag == "ul" ? TextMarkerStyle.Disc : TextMarkerStyle.Decimal;
                    list.Padding = new Thickness(20, 0, 0, 0);

                    var items = new List<JToken>();
                    if (content is JArray a) items.AddRange(a);
                    else if (content is JObject o) items.Add(o);

                    foreach (var li in items)
                    {
                        var listItem = new ListItem();
                        // Recursively parse list items so formatting works inside them
                        var childBlocks = ParseBlock(li);
                        foreach (var b in childBlocks) listItem.Blocks.Add(b);
                        list.ListItems.Add(listItem);
                    }
                    blocks.Add(list);
                }
                else if (tag == "li")
                {
                    // Unwrap LI content to find blocks inside
                    blocks.AddRange(ParseBlock(content));
                }
                else if (tag == "div")
                {
                    if (kind == "example-sentence")
                    {
                        var p = new Paragraph { Margin = new Thickness(10, 5, 0, 5) };
                        ParseInline(content, p.Inlines);
                        blocks.Add(p);
                    }
                    else
                    {
                        // --- THE FIX ---
                        // Instead of forcing a Paragraph (which mashes text),
                        // we recurse to check if this div contains a List (ul/ol).
                        blocks.AddRange(ParseBlock(content));
                    }
                }
                else
                {
                    // Fallback for spans, pure text, or unknown inline tags
                    var p = new Paragraph();
                    ParseInline(token, p.Inlines);
                    if (p.Inlines.Count > 0) blocks.Add(p);
                }
            }
            else if (token.Type == JTokenType.String)
            {
                // Naked text becomes a paragraph
                blocks.Add(new Paragraph(new Run(token.ToString())));
            }
            return blocks;
        }

        private static bool IsSenseLabel(JToken token) =>
            token is JObject obj && obj["tag"]?.ToString() == "span" &&
            obj["data"]?["content"]?.ToString() is "part-of-speech-info" or "misc-info" or "field-info" or "dialect-info";

        private void ParseInline(JToken? token, InlineCollection inlines, Brush? inheritedForeground = null)
        {
            if (token == null) return;
            if (token is JArray arr) { foreach (var child in arr) ParseInline(child, inlines, inheritedForeground); return; }

            if (token.Type == JTokenType.String)
            {
                var r = new Run(token.ToString());
                if (inheritedForeground != null) r.Foreground = inheritedForeground;
                inlines.Add(r);
                return;
            }

            if (token is JObject obj)
            {
                string? tag = obj["tag"]?.ToString();
                var content = obj["content"];
                var data = obj["data"];
                if (!_showExamples && data?["content"]?.ToString() == "example-sentence") return;

                if (tag == "span")
                {
                    string? type = data?["content"]?.ToString();
                    if (type == "part-of-speech-info") inlines.Add(CreateBadge(GetContentString(content), ColorPos));
                    else if (type is "misc-info" or "field-info" or "dialect-info") inlines.Add(CreateBadge(GetContentString(content), ColorMisc));
                    else if (type == "example-keyword")
                    {
                        var keyword = new Bold(); ParseInline(content, keyword.Inlines, inheritedForeground); inlines.Add(keyword);
                    }
                    else
                    {
                        var s = new Span(); ParseInline(content, s.Inlines, inheritedForeground); inlines.Add(s);
                    }
                }
                else if (tag == "ruby")
                {
                    if (content is JArray parts)
                    {
                        var span = new Span();
                        for (int i = 0; i < parts.Count; i++)
                        {
                            var item = parts[i];
                            if (IsRubyTag(item)) continue;
                            string baseText = GetContentString(item);
                            string rtText = "";
                            if (i + 1 < parts.Count && IsRubyTag(parts[i + 1])) rtText = GetContentString(parts[i + 1]["content"]);

                            var stack = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) };
                            if (!string.IsNullOrEmpty(rtText)) stack.Children.Add(new TextBlock { Text = rtText, FontSize = _fontSize * 0.72, Foreground = _text, Opacity = 0.78, HorizontalAlignment = HorizontalAlignment.Center });
                            stack.Children.Add(new TextBlock { Text = baseText, FontSize = _fontSize, Foreground = inheritedForeground ?? _text, HorizontalAlignment = HorizontalAlignment.Center });
                            span.Inlines.Add(new InlineUIContainer(stack) { BaselineAlignment = BaselineAlignment.Bottom });
                        }
                        inlines.Add(span);
                    }
                }
                else if (tag == "a")
                {
                    var link = new Underline();
                    ParseInline(content, link.Inlines, inheritedForeground); inlines.Add(link);
                }
                else ParseInline(content, inlines, inheritedForeground);
            }
        }

        private static bool IsRubyTag(JToken? t) => t is JObject o && o["tag"]?.ToString() == "rt";
        private static string GetContentString(JToken? t) => t?.ToString() ?? "";

        private static InlineUIContainer CreateBadge(string text, Brush bg)
        {
            var b = new Border { Background = bg, CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 1, 4, 1), Margin = new Thickness(0, 0, 4, 0) };
            b.Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.Bold };
            return new InlineUIContainer(b) { BaselineAlignment = BaselineAlignment.Center };
        }
    }
}
