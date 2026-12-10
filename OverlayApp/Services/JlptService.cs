using Microsoft.Data.Sqlite;
using Microsoft.VisualBasic.FileIO;
using OverlayApp.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace OverlayApp.Services
{
    internal sealed class JlptService
    {
        private static readonly Regex ExplicitLevel = new(@"\b(?:JLPT[_\s-]*)?N([1-5])\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex LegacyLevel = new(@"\bJLPT[_\s-]+([1-5])\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private readonly ListIndex _overrides = new();
        private readonly ListIndex _csv = new();
        internal bool HasData => _overrides.Count > 0 || _csv.Count > 0;

        internal JlptService(string root)
        {
            LoadCsvIfPresent(Path.Combine(root, "jlpt-overrides.csv"), _overrides);
            string? csv = new[] { Path.Combine(root, "jlpt.csv"), Path.Combine(root, "dic", "jlpt.csv") }
                .FirstOrDefault(File.Exists);
            if (csv != null) LoadCsvIfPresent(csv, _csv);
            else
            {
                var legacy = Path.Combine(root, "jlpt.db");
                if (File.Exists(legacy)) LoadLegacyDatabase(legacy);
            }
        }

        internal IReadOnlyList<JlptRating> GetRatings(string term, string reading, TermMetadata metadata)
        {
            var result = new List<JlptRating>();
            if (_overrides.Find(term, reading) is { } custom)
                result.Add(JlptRating.From(custom.Levels, "Study override"));
            var local = _csv.Find(term, reading);
            if (local?.Explicit == true) result.Add(JlptRating.From(local.Levels, "JLPT CSV · explicit level"));
            result.AddRange(metadata.GetRatings(term, reading));
            if (local is { Explicit: false }) result.Add(JlptRating.From(local.Levels, "JLPT CSV · legacy tags"));
            return result;
        }

        private static void LoadCsvIfPresent(string path, ListIndex index)
        {
            if (!File.Exists(path)) return;
            try
            {
                using var parser = new TextFieldParser(path);
                parser.SetDelimiters(",");
                bool first = true;
                int word = 0, reading = -1, level = -1, tags = -1;
                while (!parser.EndOfData)
                {
                    string[]? fields;
                    try { fields = parser.ReadFields(); }
                    catch (MalformedLineException) { continue; }
                    if (fields == null || fields.Length == 0) continue;
                    if (first)
                    {
                        first = false;
                        int header = Array.FindIndex(fields, x => x.ToLowerInvariant() is "expression" or "word" or "term" or "headword");
                        if (header >= 0)
                        {
                            word = header;
                            reading = Array.FindIndex(fields, x => x.ToLowerInvariant() is "reading" or "kana");
                            level = Array.FindIndex(fields, x => x.ToLowerInvariant() is "jlpt" or "level" or "jlpt_level");
                            tags = Array.FindIndex(fields, x => x.ToLowerInvariant() is "tag" or "tags");
                            continue;
                        }
                    }

                    string levelField = Field(fields, level);
                    string tagField = tags >= 0 ? Field(fields, tags) : level < 0 ? string.Join(" ", fields.Skip(1)) : "";
                    int[] explicitLevels = int.TryParse(levelField, out int n) && n is >= 1 and <= 5
                        ? new[] { n } : Matches(ExplicitLevel, levelField + " " + tagField);
                    int[] legacy = explicitLevels.Length == 0 ? Matches(LegacyLevel, levelField + " " + tagField) : Array.Empty<int>();
                    index.Add(Field(fields, word), Field(fields, reading),
                        explicitLevels.Length > 0 ? explicitLevels : legacy, explicitLevels.Length > 0);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { System.Diagnostics.Trace.WriteLine($"Could not read {path}: {ex.Message}"); }
        }

        private static string Field(string[] fields, int position) =>
            position >= 0 && position < fields.Length ? fields[position].Trim() : "";

        private static int[] Matches(Regex pattern, string text) =>
            pattern.Matches(text).Select(match => match.Groups[1].Value[0] - '0').Distinct().ToArray();

        private void LoadLegacyDatabase(string path)
        {
            try
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                    { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT word, level FROM jlpt";
                using var data = command.ExecuteReader();
                while (data.Read())
                    if (data.GetInt32(1) is >= 1 and <= 5 and int level)
                        _csv.Add(data.GetString(0), "", new[] { level }, false);
            }
            catch (SqliteException ex) { System.Diagnostics.Trace.WriteLine(ex.Message); }
        }

        private sealed record LevelsForTerm(int[] Levels, bool Explicit);

        private sealed class ListIndex
        {
            private readonly Dictionary<string, Dictionary<string, LevelsForTerm>> _terms = new(StringComparer.Ordinal);
            internal int Count => _terms.Count;

            internal void Add(string term, string reading, int[] levels, bool explicitLevel)
            {
                if (term.Length == 0 || levels.Length == 0) return;
                if (!_terms.TryGetValue(term, out var readings)) _terms[term] = readings = new(StringComparer.Ordinal);
                string kana = reading == "*" ? "" : AnkiService.NormalizeReading(reading);
                var next = new LevelsForTerm(levels, explicitLevel);
                if (readings.TryGetValue(kana, out var current))
                {
                    if (current.Explicit && !explicitLevel) return;
                    if (current.Explicit == explicitLevel)
                        next = new LevelsForTerm(current.Levels.Concat(levels).Distinct().ToArray(), explicitLevel);
                }
                readings[kana] = next;
            }

            internal LevelsForTerm? Find(string term, string reading)
            {
                if (!_terms.TryGetValue(term, out var readings)) return null;
                string kana = AnkiService.NormalizeReading(reading);
                if (readings.TryGetValue(kana, out var exact)) return exact;
                if (kana.Length > 0) return readings.GetValueOrDefault("");
                var distinct = readings.Values.SelectMany(value => value.Levels).Distinct().ToArray();
                return new LevelsForTerm(distinct, readings.Values.All(value => value.Explicit));
            }
        }
    }
}
