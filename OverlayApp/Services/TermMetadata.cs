using Newtonsoft.Json.Linq;
using OverlayApp.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;

namespace OverlayApp.Services
{
    internal sealed class TermMetadata
    {
        private static readonly Regex Level = new(@"^N([1-5])\*?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private readonly Dictionary<string, List<Metadata>> _terms = new(StringComparer.Ordinal);
        internal bool HasJlpt { get; private set; }

        internal TermMetadata(string root)
        {
            var directory = Path.Combine(root, "dictionaries");
            var paths = new List<string> { Path.Combine(root, "jitendex.zip"), Path.Combine(root, "jlpt.zip") };
            if (Directory.Exists(directory)) paths.AddRange(Directory.EnumerateFiles(directory, "*.zip").Order(StringComparer.Ordinal));
            foreach (string path in paths.Where(File.Exists))
            {
                try { Load(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Newtonsoft.Json.JsonException or InvalidOperationException or FormatException)
                { System.Diagnostics.Trace.WriteLine($"Could not load metadata from {path}: {ex.Message}"); }
            }
        }

        internal IReadOnlyList<JlptRating> GetRatings(string term, string reading) =>
            Find(term, reading).Where(x => x.Level != 0).GroupBy(x => x.Source)
                .Select(group => JlptRating.From(group.Select(x => x.Level), group.Key)).ToArray();

        internal IEnumerable<string> Describe(string term, string reading)
        {
            foreach (var group in Find(term, reading).Where(m => m.Level == 0).GroupBy(m => (m.Source, m.Kind)))
            {
                string values = string.Join(", ", group.Select(m => m.Value).Distinct());
                yield return $"{group.Key.Kind} · {values} ({group.Key.Source})";
            }
        }

        private IEnumerable<Metadata> Find(string term, string reading)
        {
            if (!_terms.TryGetValue(term, out var values)) return Array.Empty<Metadata>();
            string kana = AnkiService.NormalizeReading(reading);
            return values.Where(value => value.Reading.Length == 0 || value.Reading == kana);
        }

        private void Load(string path)
        {
            using var zip = ZipFile.OpenRead(path);
            var banks = zip.Entries.Where(entry => entry.Name.StartsWith("term_meta_bank_", StringComparison.Ordinal) &&
                entry.Name.EndsWith(".json", StringComparison.Ordinal)).ToArray();
            if (banks.Length == 0) return;
            string source = Path.GetFileNameWithoutExtension(path);
            var index = zip.GetEntry("index.json");
            if (index != null)
            {
                using var reader = new StreamReader(index.Open());
                source = JObject.Parse(reader.ReadToEnd()).Value<string>("title") ?? source;
            }
            foreach (var bank in banks)
            {
                using var reader = new StreamReader(bank.Open());
                using var json = new Newtonsoft.Json.JsonTextReader(reader);
                foreach (var row in JArray.Load(json).OfType<JArray>())
                {
                    if (row.Count != 3 || row[0]?.Type != JTokenType.String || row[1]?.Type != JTokenType.String) continue;
                    string term = row[0]!.ToString();
                    string kind = row[1]!.ToString();
                    var data = row[2];
                    var item = data as JObject;
                    string reading = AnkiService.NormalizeReading(item?.Value<string>("reading") ?? "");
                    switch (kind)
                    {
                        case "freq":
                            var frequency = item?["frequency"] ?? data;
                            string? display = frequency is JObject frequencyObject
                                ? frequencyObject.Value<string>("displayValue") ?? frequencyObject["value"]?.ToString()
                                : frequency?.ToString();
                            if (string.IsNullOrWhiteSpace(display)) break;
                            var match = Level.Match(display.Trim());
                            if (match.Success && source.Contains("JLPT", StringComparison.OrdinalIgnoreCase))
                                Add(term, new(source, "JLPT", reading, display, int.Parse(match.Groups[1].Value)));
                            else
                                Add(term, new(source, "Frequency", reading, display));
                            break;
                        case "pitch" when (item?["pitches"]) is JArray pitches:
                            var positions = pitches.OfType<JObject>().Select(pitch => pitch["position"])
                                .Where(position => position?.Type == JTokenType.Integer)
                                .Select(position => position!.Value<int>()).Where(position => position >= 0).Distinct();
                            foreach (int position in positions)
                                Add(term, new(source, "Pitch accent", reading, position == 0 ? "0 (flat)" : $"{position} (drop after mora {position})"));
                            break;
                        case "ipa" when (item?["transcriptions"]) is JArray transcriptions:
                            foreach (var transcription in transcriptions.OfType<JObject>())
                                if (transcription.Value<string>("ipa") is { Length: > 0 } ipa)
                                    Add(term, new(source, "IPA", reading, ipa));
                            break;
                    }
                }
            }
        }

        private void Add(string term, Metadata metadata)
        {
            if (!_terms.TryGetValue(term, out var values)) _terms[term] = values = new List<Metadata>();
            values.Add(metadata);
            HasJlpt |= metadata.Level != 0;
        }

        private record Metadata(string Source, string Kind, string Reading, string Value, int Level = 0);
    }
}
