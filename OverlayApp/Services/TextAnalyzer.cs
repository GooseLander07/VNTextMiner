using System.Collections.Generic;
using System.IO;
using System;
using System.Linq;
using NMeCab;
using OverlayApp.Models;

namespace OverlayApp.Services
{
    public class TextAnalyzer
    {
        private readonly MeCabTagger? _tagger;
        private readonly object _parseLock = new object();
        private sealed record Morpheme(Token Word, string Detail, string Role, string ConjugationType, string Form);
        private static readonly HashSet<string> ContractedAuxiliaries = new(StringComparer.Ordinal)
            { "てる", "でる", "とく", "どく", "ちゃう", "じゃう", "ちまう", "じまう" };
        public string? Error { get; }
        private readonly List<char> _punctuation = new List<char> {
            '。', '、', '「', '」', '（', '）', '！', '？', '…', ' ', '　',
            '・', '”', '“', '『', '』'
        };

        public TextAnalyzer()
        {
            try
            {
                string baseDir = AppContext.BaseDirectory;

                // 1. Init MeCab
                string dicPath = Path.Combine(baseDir, "dic", "ipadic");
                if (!Directory.Exists(dicPath)) dicPath = Path.Combine(baseDir, "dic");

                if (Directory.Exists(dicPath)) _tagger = MeCabTagger.Create(dicPath);
                else _tagger = MeCabTagger.Create();

            }
            catch (Exception ex) { Error = "Place the extracted MeCab IPADIC files in dic/ next to OverlayApp.exe. " + ex.Message; }
        }

        public List<Token> Analyze(string text)
        {
            if (_tagger == null || string.IsNullOrWhiteSpace(text))
                return new List<Token>();

            lock (_parseLock)
                return AnalyzeText(text, _tagger);
        }

        private List<Token> AnalyzeText(string text, MeCabTagger tagger)
        {
            var tokens = new List<Morpheme>();
            var nodes = tagger.Parse(text);
            int cursor = 0;

            foreach (var node in nodes)
            {
                if (node.Stat == MeCabNodeStat.Bos || node.Stat == MeCabNodeStat.Eos) continue;
                if (string.IsNullOrEmpty(node.Surface)) continue;

                string[] features = node.Feature?.Split(',') ?? Array.Empty<string>();
                string surface = node.Surface;
                string originalForm = features.Length > 6 ? features[6] : surface;
                string reading = features.Length > 7 ? features[7] : surface;
                string pos = features.Length > 0 ? features[0] : "";

                if (originalForm == "*") originalForm = surface;
                if (reading == "*") reading = surface;
                int start = text.IndexOf(surface, cursor, StringComparison.Ordinal);
                if (start < 0) continue;
                cursor = start + surface.Length;

                var t = new Token
                {
                    Surface = surface,
                    OriginalForm = originalForm,
                    Reading = reading,
                    PartOfSpeech = pos,
                    Start = start,
                    IsWord = !_punctuation.Contains(surface[0]) && surface.Any(char.IsLetterOrDigit)
                };

                tokens.Add(new Morpheme(t, features.ElementAtOrDefault(1) ?? "", features.ElementAtOrDefault(2) ?? "",
                    features.ElementAtOrDefault(4) ?? "", features.ElementAtOrDefault(5) ?? ""));
            }

            return PostProcessTokens(tokens);
        }

        private List<Token> PostProcessTokens(List<Morpheme> parts)
        {
            var processedTokens = new List<Token>();
            for (int i = 0; i < parts.Count; i++)
            {
                int start = i;
                var stem = parts[i];
                var word = stem.Word;
                var labels = new List<string>();
                string lemma = word.OriginalForm;
                string fallback = "";
                if (stem.Detail == "サ変接続" && i + 1 < parts.Count && Adjacent(stem, parts[i + 1]) &&
                    parts[i + 1].Word.PartOfSpeech == "動詞" && parts[i + 1].Word.OriginalForm == "する")
                {
                    fallback = lemma;
                    lemma += "する";
                    stem = parts[++i];
                }

                while (i + 1 < parts.Count && Adjacent(parts[i], parts[i + 1]) &&
                    IsEnding(parts, i, stem, i == start))
                {
                    var ending = parts[++i];
                    string? label = DescribeEnding(ending, parts[i - 1]);
                    if (label != null && !labels.Contains(label)) labels.Add(label);
                }

                var group = parts.GetRange(start, i - start + 1);
                word.Surface = string.Concat(group.Select(p => p.Word.Surface));
                word.Reading = string.Concat(group.Select(p => p.Word.Reading));
                word.OriginalForm = lemma;
                word.DictionaryFallback = fallback;
                word.MayBePotential = fallback == "" && stem.Word.PartOfSpeech == "動詞" &&
                    stem.ConjugationType == "一段" && stem.Detail == "自立";
                if (labels.Count > 1) labels.Remove("Te-form");
                if (labels.Count == 0 && word.Surface != lemma)
                    labels.Add(stem.Form.StartsWith("命令", StringComparison.Ordinal) ? "Imperative" : "Inflected form");
                word.Inflection = string.Join(" · ", labels);
                processedTokens.Add(word);
            }
            return processedTokens;
        }

        private static bool Adjacent(Morpheme left, Morpheme right) =>
            left.Word.Start + left.Word.Surface.Length == right.Word.Start;

        private static bool IsEnding(List<Morpheme> parts, int previousIndex, Morpheme stem, bool firstEnding)
        {
            var previous = parts[previousIndex];
            var next = parts[previousIndex + 1];
            string pos = next.Word.PartOfSpeech;
            string form = next.Word.OriginalForm;
            bool predicate = stem.Word.PartOfSpeech is "動詞" or "形容詞" or "助動詞";
            bool noun = stem.Word.PartOfSpeech == "名詞";

            if (pos == "助動詞")
                return predicate || noun && (!firstEnding || form is "だ" or "です");
            if (!predicate && !noun) return false;
            if (next.Role == "助動詞語幹" && next.Detail == "接尾") return predicate;
            if (pos is "動詞" or "形容詞")
            {
                if (predicate && (next.Detail == "接尾" ||
                    next.Detail == "非自立" && ContractedAuxiliaries.Contains(form))) return true;
                if (next.Detail == "非自立" && previous.Word.OriginalForm is "て" or "で") return true;
                if (form == "ある" && (stem.Word.PartOfSpeech == "形容詞" && previous.Form == "連用テ接続" ||
                    !firstEnding && previous.Word.OriginalForm is "じゃ" or "は"))
                {
                    int following = previousIndex + 2;
                    return following < parts.Count && Adjacent(next, parts[following]) &&
                        parts[following].Word.OriginalForm == "ます";
                }
                return false;
            }
            if (pos != "助詞") return false;
            if (next.Detail == "接続助詞" && form is "て" or "で" or "ば" or "ながら" or "つつ") return predicate;
            if (form is "たり" or "だり" && next.Detail is "接続助詞" or "並立助詞") return predicate;
            if (form == "も" && previous.Word.OriginalForm is "て" or "で") return predicate;
            int after = previousIndex + 2;
            if (!noun || after >= parts.Count || !Adjacent(next, parts[after])) return false;
            string followingForm = parts[after].Word.OriginalForm;
            return form == "じゃ" && followingForm is "ない" or "ある" ||
                form == "で" && followingForm == "は" && after + 1 < parts.Count &&
                    Adjacent(parts[after], parts[after + 1]) && parts[after + 1].Word.OriginalForm is "ない" or "ある" ||
                form == "は" && !firstEnding && previous.Word.OriginalForm == "で" && followingForm is "ない" or "ある";
        }

        private static string? DescribeEnding(Morpheme ending, Morpheme previous)
        {
            string form = ending.Word.OriginalForm;
            if (form == "ない" && ending.Form.StartsWith("仮定", StringComparison.Ordinal))
                return ending.Form.Contains("縮約", StringComparison.Ordinal) ? "Negative conditional (contracted)" : "Negative";
            return form switch
            {
                "ます" or "です" => "Polite",
                "ない" or "ぬ" or "ず" or "ん" => "Negative",
                "た" when ending.Form.StartsWith("仮定", StringComparison.Ordinal) => "Conditional (-tara)",
                "た" => "Past / perfective",
                "たい" or "たがる" => "Desire",
                "う" or "よう" => "Volitional",
                "ば" => "Conditional",
                "で" when previous.Word.OriginalForm == "ない" => "Without doing",
                "て" or "で" when ending.Detail == "接続助詞" => "Te-form",
                "も" => "Concessive",
                "たり" or "だり" => "Listing actions",
                "れる" or "られる" => "Passive / potential / honorific",
                "せる" or "させる" => "Causative",
                "いる" or "てる" or "でる" => "Progressive / resulting state",
                "しまう" or "ちゃう" or "じゃう" or "ちまう" or "じまう" => "Completion",
                "おく" or "とく" or "どく" => "Doing in advance",
                "みる" => "Trying an action",
                "くる" or "いく" => "Direction / change over time",
                "そう" when previous.Form == "基本形" => "Hearsay",
                "そう" => "Appearance",
                "だ" when ending.Word.Surface == "な" => "Attributive",
                "だ" or "じゃ" => "Copula",
                "ある" when previous.Word.PartOfSpeech == "形容詞" => null,
                _ when ending.Detail == "非自立" => $"{form} auxiliary",
                _ => null
            };
        }
    }
}
