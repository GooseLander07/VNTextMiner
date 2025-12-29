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
        private MeCabTagger? _tagger;
        private JlptService _jlptService; // New Service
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

                // 2. Init JLPT DB
                _jlptService = new JlptService();
            }
            catch { _tagger = null; _jlptService = new JlptService(); }
        }

        public List<Token> Analyze(string text)
        {
            if (_tagger == null || string.IsNullOrWhiteSpace(text))
                return new List<Token> { new Token { Surface = "MeCab Error", IsWord = false } };

            var tokens = new List<Token>();
            var nodes = _tagger.Parse(text);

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

                var t = new Token
                {
                    Surface = surface,
                    OriginalForm = originalForm,
                    Reading = reading,
                    PartOfSpeech = pos,
                    IsWord = !_punctuation.Contains(surface[0])
                };

                // --- NEW LOOKUP ---
                if (t.IsWord)
                {
                    // Check Dictionary Form First
                    int lvl = _jlptService.GetLevel(t.OriginalForm);

                    // If not found, check Surface
                    if (lvl == 0) lvl = _jlptService.GetLevel(t.Surface);

                    t.JlptLevel = lvl;
                }

                tokens.Add(t);
            }

            return PostProcessTokens(tokens);
        }

        private List<Token> PostProcessTokens(List<Token> originalTokens)
        {
            // ... (Keep existing PostProcessTokens logic EXACTLY as it was in previous step) ...
            // Re-pasting for safety:
            if (originalTokens.Count < 2) return originalTokens;

            var processedTokens = new List<Token>();
            var suffixesToMerge = new HashSet<string> {
                "ない", "ず", "ぬ", "ん", "まい", "ます", "です", "た", "だ",
                "う", "よう", "たい", "たがる", "れる", "られる", "せる", "させる",
                "て", "で", "ば", "たり", "だり"
            };

            for (int i = 0; i < originalTokens.Count; i++)
            {
                var currentToken = originalTokens[i];

                while (i + 1 < originalTokens.Count)
                {
                    var nextToken = originalTokens[i + 1];

                    bool isBaseMergeable = currentToken.PartOfSpeech.Contains("動詞") ||
                                           currentToken.PartOfSpeech.Contains("形容詞") ||
                                           currentToken.PartOfSpeech.Contains("助動詞");

                    bool isNextAux = nextToken.PartOfSpeech.Contains("助動詞");
                    bool isNextParticle = nextToken.PartOfSpeech.Contains("助詞") && suffixesToMerge.Contains(nextToken.OriginalForm);
                    bool isTargetSuffix = (isNextAux || isNextParticle) && suffixesToMerge.Contains(nextToken.OriginalForm);

                    if (isBaseMergeable && isTargetSuffix)
                    {
                        var mergedToken = new Token
                        {
                            Surface = currentToken.Surface + nextToken.Surface,
                            Reading = currentToken.Reading + nextToken.Reading,
                            PartOfSpeech = currentToken.PartOfSpeech,
                            IsWord = true,
                            OriginalForm = currentToken.OriginalForm,
                            JlptLevel = currentToken.JlptLevel // Keep root level
                        };

                        currentToken = mergedToken;
                        i++;
                    }
                    else break;
                }
                processedTokens.Add(currentToken);
            }
            return processedTokens;
        }
    }
}