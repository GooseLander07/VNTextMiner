using OverlayApp.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;

namespace OverlayApp.Services
{
    internal record WordMatch(LexicalEntry Entry, int Length, int TokenCount, string Inflection);

    internal sealed class JapaneseLookup(DictionaryService dictionary, JlptService jlpt, TermMetadata metadata)
    {
        private const int MaxCharacters = 24;
        internal bool HasJlptData => jlpt.HasData || metadata.HasJlpt;

        internal IReadOnlyList<(WordMatch Match, DictionaryEntry Entry)> Find(
            SentenceEntry sentence, int start, bool singleToken = false)
        {
            var groups = Resolve(sentence, BuildQueries(sentence, start, singleToken), start)
                .GroupBy(match => (match.Entry.Headword, Reading: AnkiService.NormalizeReading(
                    string.IsNullOrEmpty(match.Entry.Reading) ? match.Entry.Headword : match.Entry.Reading)))
                .Take(10).ToArray();
            var entries = dictionary.LoadDefinitions(groups.Select(group => group.Select(match => match.Entry).ToArray()));
            return groups.Zip(entries, (group, entry) => (group.First(), entry)).ToArray();
        }

        internal List<Token> Tokenize(string text, TextAnalyzer? analyzer)
        {
            var tokens = analyzer?.Analyze(text) ?? new List<Token>();
            if (!dictionary.IsLoaded || string.IsNullOrWhiteSpace(text)) return tokens;
            if (tokens.Count == 0) tokens = TokenizeWithoutAnalyzer(text);
            return GroupKatakana(text, tokens);
        }

        private List<Token> TokenizeWithoutAnalyzer(string text)
        {
            var tokens = new List<Token>();
            // Build the same prefix candidates at each character boundary for dictionary-only segmentation.
            var plans = new Dictionary<int, (Token Token, List<Query> Queries)>();
            for (int offset = 0; offset < text.Length;)
            {
                int size = char.IsSurrogatePair(text, offset) ? 2 : 1;
                var token = new Token { Surface = text.Substring(offset, size), Start = offset, IsWord = IsTermCharacter(text, offset) };
                var sentence = new SentenceEntry { Text = text, Tokens = new ObservableCollection<Token> { token } };
                plans[offset] = (token, token.IsWord ? BuildQueries(sentence, 0, false) : new List<Query>());
                offset += size;
            }
            var candidates = dictionary.FindCandidates(plans.Values.SelectMany(plan => plan.Queries.Select(query => query.Term)));
            for (int offset = 0; offset < text.Length;)
            {
                var (token, queries) = plans[offset];
                var match = Rank(queries, candidates, token).FirstOrDefault();
                if (match != null)
                {
                    token.Surface = text.Substring(offset, match.Length);
                    token.OriginalForm = match.Entry.Headword;
                    token.Reading = match.Entry.Reading;
                    token.Inflection = match.Inflection;
                }
                else token.OriginalForm = token.Surface;
                tokens.Add(token);
                offset += token.Surface.Length;
            }
            return tokens;
        }

        private List<Token> GroupKatakana(string text, List<Token> tokens)
        {
            var runs = new List<(int First, int Count, string Surface, string Term, string? Repair)>();
            int first = 0;
            for (int start = 0; start < text.Length;)
            {
                if (!IsKatakanaRunCharacter(text, start) || KatakanaText.IsMark(text[start]))
                {
                    start++;
                    continue;
                }
                int end = start + 1;
                while (end < text.Length && IsKatakanaRunCharacter(text, end)) end++;
                while (first < tokens.Count && tokens[first].Start < start) first++;
                int next = first;
                while (next < tokens.Count && tokens[next].Start < end) next++;
                if (next > first && tokens[first].Start == start &&
                    tokens[next - 1].Start + tokens[next - 1].Surface.Length == end)
                {
                    string surface = text[start..end];
                    string term = KatakanaText.Normalize(surface);
                    if (term.Count(KatakanaText.IsLetter) >= 2)
                        runs.Add((first, next - first, surface, term, KatakanaText.RepairLookalike(term)));
                }
                start = end;
            }
            if (runs.Count == 0) return tokens;

            var candidates = dictionary.FindCandidates(runs.SelectMany(run =>
                new[] { run.Term, run.Repair }.OfType<string>().Concat(tokens.Skip(run.First).Take(run.Count)
                    .Select(piece => KatakanaText.Normalize(piece.Surface)))));
            var grouped = new List<Token>(tokens.Count);
            int copied = 0;
            foreach (var run in runs)
            {
                var original = candidates[run.Term];
                var entry = original.FirstOrDefault(candidate => candidate.Headword == run.Term);
                if (entry == null && run.Repair != null)
                    entry = candidates[run.Repair].FirstOrDefault(candidate => candidate.Headword == run.Repair);
                bool pureKatakana = run.Term.All(c => KatakanaText.IsLetter(c) || KatakanaText.IsMark(c));
                if (entry == null && !pureKatakana) continue;
                if (entry == null && run.Count > 1 && tokens.Skip(run.First).Take(run.Count).All(piece =>
                    candidates[KatakanaText.Normalize(piece.Surface)].Count > 0)) continue;
                entry ??= original.FirstOrDefault();
                while (copied < run.First) grouped.Add(tokens[copied++]);
                grouped.Add(new Token
                {
                    Surface = run.Surface,
                    Start = tokens[run.First].Start,
                    OriginalForm = entry?.Headword ?? run.Surface,
                    Reading = entry?.Reading ?? run.Term,
                    PartOfSpeech = run.Count == 1 ? tokens[run.First].PartOfSpeech : "名詞",
                    KatakanaRun = true,
                    UnmatchedKatakana = entry == null
                });
                copied += run.Count;
            }
            grouped.AddRange(tokens.Skip(copied));
            return grouped;
        }

        private static bool IsKatakanaRunCharacter(string text, int index)
        {
            char value = text[index];
            if (KatakanaText.IsLetter(value) || KatakanaText.IsMark(value)) return true;
            bool afterKana = index > 0 && (KatakanaText.IsLetter(text[index - 1]) || KatakanaText.IsMark(text[index - 1]));
            bool beforeKana = index + 1 < text.Length && KatakanaText.IsLetter(text[index + 1]);
            return KatakanaText.KatakanaLookalike(value) != value && beforeKana ||
                KatakanaText.IsDash(value) && afterKana && beforeKana;
        }

        internal Dictionary<Token, string> GroupSplitHiragana(string text, List<Token> tokens)
        {
            var corrections = new Dictionary<Token, string>();
            if (!dictionary.IsLoaded) return corrections;

            var spans = new List<(int First, int Last, string Spelling, string? Alternate, bool DetachParticle)>();
            for (int first = 0; first + 1 < tokens.Count; first++)
            {
                var left = tokens[first];
                if (!IsHiraganaWord(left)) continue;
                bool dictionaryOnly = left.PartOfSpeech.Length == 0;
                if (!dictionaryOnly && (left.Surface.Length < 2 || left.Surface[^1] is not ('っ' or 'つ'))) continue;
                string spelling = left.Surface;
                int previousEnd = left.Start + left.Surface.Length;
                int sokuon = -1;
                for (int last = first + 1; last < tokens.Count; last++)
                {
                    var right = tokens[last];
                    if (right.Surface.All(IsOcrSpace)) continue;
                    if (!IsHiraganaWord(right) || spelling.Length + right.Surface.Length > 12) break;
                    var gap = text.AsSpan(previousEnd, right.Start - previousEnd);
                    if (gap.Length > 2 || gap.ContainsAnyExcept(' ', '　')) break;
                    if (spelling.Length >= 2 && (spelling[^1] is 'っ' or 'つ') && sokuon < 0)
                        sokuon = spelling.Length - 1;
                    if (sokuon < 0 && (!dictionaryOnly || gap.Length > 0)) break;
                    spelling += right.Surface;
                    previousEnd = right.Start + right.Surface.Length;
                    if (sokuon < 0 || spelling.Length < 4) continue;
                    string? alternate = RepairKanaAfterSokuon(spelling, sokuon);
                    // MeCab can absorb the following particle into the unrecognized second fragment.
                    if (right.Surface.Length > 1 && spelling.Length > 4 && "とがをはにでものへ".Contains(right.Surface[^1]))
                        spans.Add((first, last, spelling[..^1], alternate?[..^1], true));
                    spans.Add((first, last, spelling, alternate, false));
                }
            }
            if (spans.Count == 0) return corrections;

            var candidates = dictionary.FindCandidates(spans.SelectMany(span =>
                span.Alternate == null ? new[] { span.Spelling } : new[] { span.Spelling, span.Alternate }));
            var grouped = new List<Token>(tokens.Count);
            int copied = 0;
            foreach (var group in spans.GroupBy(span => span.First))
            {
                if (group.Key < copied) continue;
                foreach (var span in group.Reverse())
                {
                    var entry = candidates[span.Spelling].FirstOrDefault(candidate => candidate.Headword == span.Spelling);
                    if (entry == null && span.Alternate != null)
                        entry = candidates[span.Alternate].FirstOrDefault(candidate => candidate.Headword == span.Alternate);
                    if (entry == null) continue;

                    while (copied < span.First) grouped.Add(tokens[copied++]);
                    int start = tokens[span.First].Start;
                    int end = tokens[span.Last].Start + tokens[span.Last].Surface.Length;
                    if (span.DetachParticle) end--;
                    var merged = new Token { Start = start, Surface = text[start..end], OriginalForm = entry.Headword, Reading = entry.Reading };
                    if (merged.Surface != entry.Headword) corrections.Add(merged, entry.Headword);
                    grouped.Add(merged);
                    if (span.DetachParticle)
                    {
                        string particle = text[end..(end + 1)];
                        grouped.Add(new Token { Start = end, Surface = particle, OriginalForm = particle, PartOfSpeech = "助詞" });
                    }
                    copied = span.Last + 1;
                    break;
                }
            }
            if (copied > 0)
            {
                grouped.AddRange(tokens.Skip(copied));
                tokens.Clear();
                tokens.AddRange(grouped);
            }
            return corrections;
        }

        private static bool IsHiraganaWord(Token token) =>
            token.IsWord && token.PartOfSpeech is not ("助詞" or "助動詞") &&
            token.Surface.All(c => c is >= 'ぁ' and <= 'ゖ' or 'ゝ' or 'ゞ');

        private static bool IsOcrSpace(char c) => c is ' ' or '　';

        private static string? RepairKanaAfterSokuon(string spelling, int sokuon)
        {
            if (spelling[sokuon] == 'つ')
                return spelling[..sokuon] + 'っ' + spelling[(sokuon + 1)..];

            // The OCR engine can miss a small circle or read it as dakuten.
            int hRow = "はひふへほばびぶべぼ".IndexOf(spelling[sokuon + 1]);
            return hRow < 0 ? null : spelling[..(sokuon + 1)] + "ぱぴぷぺぽ"[hRow % 5] + spelling[(sokuon + 2)..];
        }

        internal void RateTokens(SentenceEntry sentence)
        {
            if (!dictionary.IsLoaded) return;
            var plans = new List<(Token Token, List<Query> Queries)>();
            for (int i = 0; i < sentence.Tokens.Count; i++)
                if (sentence.Tokens[i].IsWord)
                    plans.Add((sentence.Tokens[i], BuildQueries(sentence, i, false)));
            var candidates = dictionary.FindCandidates(plans.SelectMany(plan => plan.Queries.Select(query => query.Term)));
            foreach (var (token, queries) in plans)
            {
                var match = Rank(queries, candidates, token).FirstOrDefault();
                token.JlptLevel = match == null ? 0 : GetRatings(match.Entry).FirstOrDefault()?.Level ?? 0;
            }
        }

        internal IReadOnlyList<JlptRating> GetRatings(LexicalEntry entry) =>
            jlpt.GetRatings(entry.Headword, entry.Reading, metadata);

        internal IEnumerable<string> DescribeMetadata(LexicalEntry entry) => metadata.Describe(entry.Headword, entry.Reading);

        private IEnumerable<WordMatch> Resolve(SentenceEntry sentence, List<Query> queries, int start)
        {
            var candidates = dictionary.FindCandidates(queries.Select(query => query.Term));
            return Rank(queries, candidates, sentence.Tokens[start]);
        }

        private static IEnumerable<WordMatch> Rank(List<Query> queries,
            Dictionary<string, IReadOnlyList<LexicalEntry>> candidates, Token token)
        {
            string reading = AnkiService.NormalizeReading(token.Reading);
            return queries
                .SelectMany(query => candidates.GetValueOrDefault(query.Term, Array.Empty<LexicalEntry>())
                    .Where(entry => (!query.ExactOnly || entry.Headword == query.Term) &&
                        (query.Rules == null || FitsRules(entry, query.Rules)))
                    .Select(entry => (Query: query, Entry: entry,
                        Exact: entry.Headword == query.Term,
                        Reading: query.Count == 1 && query.Length == token.Surface.Length && reading.Length > 0 &&
                            AnkiService.NormalizeReading(entry.Reading) == reading)))
                .OrderByDescending(match => token.KatakanaRun && match.Exact)
                .ThenByDescending(match => match.Query.Length)
                .ThenByDescending(match => match.Query.Priority)
                .ThenByDescending(match => match.Exact)
                .ThenByDescending(match => match.Reading)
                .ThenByDescending(match => match.Entry.Score)
                .ThenBy(match => match.Entry.Id)
                .DistinctBy(match => match.Entry.Id)
                .Select(match => new WordMatch(match.Entry, match.Query.Length, match.Query.Count, match.Query.Inflection));
        }

        private static List<Query> BuildQueries(SentenceEntry sentence, int start, bool singleToken)
        {
            var token = sentence.Tokens[start];
            int position = token.Start;
            int stop = Math.Min(sentence.Text.Length, position + (singleToken ? token.Surface.Length : MaxCharacters));
            var queries = new List<Query>();
            var ends = new HashSet<int>();
            for (int i = start; i < sentence.Tokens.Count && sentence.Tokens[i].Start < stop; i++)
                ends.Add(sentence.Tokens[i].Start + sentence.Tokens[i].Surface.Length);
            int tokenCount = 1;
            for (int end = position; end < stop; end++)
            {
                if (!IsTermCharacter(sentence.Text, end) &&
                    !(KatakanaText.IsDash(sentence.Text[end]) && IsKatakanaRunCharacter(sentence.Text, end))) break;
                if (char.IsHighSurrogate(sentence.Text[end])) end++;
                if (end >= stop) break;
                while (start + tokenCount < sentence.Tokens.Count && sentence.Tokens[start + tokenCount].Start <= end)
                    tokenCount++;
                string term = sentence.Text[position..(end + 1)];
                int length = term.Length;
                if (token.KatakanaRun && length < token.Surface.Length) continue;
                if (term.Any(KatakanaText.IsLetter))
                {
                    term = KatakanaText.Normalize(term);
                    if (length == token.Surface.Length && KatakanaText.RepairLookalike(term) is { } repair)
                        queries.Add(new Query(repair, length, tokenCount,
                            token.KatakanaRun && token.OriginalForm == repair ? 3 : 1, ExactOnly: true));
                }
                queries.Add(new Query(term, length, tokenCount, 2));
                if (ends.Contains(end + 1) || end + 1 == stop)
                {
                    if (tokenCount == 1 && token.Inflection.Length > 0)
                        AddMorphemeQueries(queries, token, length);
                    else if (tokenCount > 1 && sentence.Tokens[start + tokenCount - 1] is { } tail &&
                        tail.OriginalForm != tail.Surface && tail.Inflection.Length > 0)
                    {
                        queries.Add(new Query(sentence.Text[position..tail.Start] + tail.OriginalForm, length,
                            tokenCount, 3, tail.Inflection));
                    }
                    AddRuleQueries(queries, term, tokenCount);
                }
            }
            return queries;
        }

        private static void AddMorphemeQueries(List<Query> queries, Token token, int length)
        {
            if (token.OriginalForm != token.Surface)
                queries.Add(new Query(token.OriginalForm, length, 1, 4, token.Inflection));
            if (token.DictionaryFallback.Length > 0)
                queries.Add(new Query(token.DictionaryFallback, length, 1, 3, token.Inflection));
            string lemma = token.OriginalForm;
            if (!token.MayBePotential || lemma.Length < 3 || lemma[^1] != 'る') return;
            int ending = "えけげせてねべめれ".IndexOf(lemma[^2]);
            if (ending >= 0)
                queries.Add(new Query(lemma[..^2] + "うくぐすつぬぶむる"[ending], length, 1, 1,
                    $"Potential · {token.Inflection}", "v5"));
        }

        private static void AddRuleQueries(List<Query> queries, string term, int count)
        {
            foreach (var (suffix, replacement, rule, inflection) in Deinflections)
                if (term.Length > suffix.Length && term.EndsWith(suffix, StringComparison.Ordinal))
                    queries.Add(new Query(term[..^suffix.Length] + replacement, term.Length, count, 1, inflection, rule));
        }

        private static bool FitsRules(LexicalEntry entry, string rules) =>
            entry.Rules.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(rule => rule.StartsWith(rules, StringComparison.Ordinal));

        private static bool IsTermCharacter(string text, int offset)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(text, offset);
            return category is UnicodeCategory.OtherLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.UppercaseLetter
                or UnicodeCategory.ModifierLetter or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber
                or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
        }

        private record Query(string Term, int Length, int Count, int Priority, string Inflection = "",
            string? Rules = null, bool ExactOnly = false);

        private static readonly (string Suffix, string Replacement, string Rule, string Inflection)[] Deinflections =
        {
            ("かった", "い", "adj-i", "Past"), ("くなかった", "い", "adj-i", "Negative · Past"),
            ("くない", "い", "adj-i", "Negative"), ("ければ", "い", "adj-i", "Conditional"),
            ("ました", "る", "v1", "Polite · Past"), ("ませんでした", "る", "v1", "Polite · Negative · Past"),
            ("ます", "る", "v1", "Polite"), ("なかった", "る", "v1", "Negative · Past"),
            ("ない", "る", "v1", "Negative"), ("て", "る", "v1", "Te-form"), ("た", "る", "v1", "Past"),
            ("いた", "く", "v5", "Past"), ("いて", "く", "v5", "Te-form"),
            ("いだ", "ぐ", "v5", "Past"), ("いで", "ぐ", "v5", "Te-form"),
            ("した", "す", "v5", "Past"), ("して", "す", "v5", "Te-form"),
            ("った", "う", "v5", "Past"), ("った", "つ", "v5", "Past"), ("った", "る", "v5", "Past"),
            ("って", "う", "v5", "Te-form"), ("って", "つ", "v5", "Te-form"), ("って", "る", "v5", "Te-form"),
            ("んだ", "む", "v5", "Past"), ("んだ", "ぶ", "v5", "Past"), ("んだ", "ぬ", "v5", "Past"),
            ("んで", "む", "v5", "Te-form"), ("んで", "ぶ", "v5", "Te-form"), ("んで", "ぬ", "v5", "Te-form"),
            ("しました", "する", "vs", "Polite · Past"), ("した", "する", "vs", "Past")
        };
    }
}
