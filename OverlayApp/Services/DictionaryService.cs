using Microsoft.Data.Sqlite;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OverlayApp.Models;
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace OverlayApp.Services
{
    internal record LexicalEntry(long Id, string Headword, string Reading, int Score, string Rules);

    public class DictionaryService
    {
        private const int DbVersion = 14;
        private readonly ConcurrentDictionary<string, IReadOnlyList<LexicalEntry>> _candidates = new(StringComparer.Ordinal);
        private string? _dbPath;
        private bool _legacyIndex;
        public bool IsLoaded { get; private set; } = false;
        public event Action<string>? StatusUpdate;

        public Task InitializeAsync(string zipPath) => Task.Run(() =>
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VNTextMiner", "Data");
            string index = Path.Combine(directory, "dict.db");
            var archive = new FileInfo(zipPath);
            string? source = archive.Exists ? $"{archive.Length}:{archive.LastWriteTimeUtc.Ticks}" : null;
            if (HasIndex(index, DbVersion, source))
            {
                _dbPath = index;
                IsLoaded = true;
                return;
            }

            if (!archive.Exists)
            {
                string legacy = Path.Combine(AppContext.BaseDirectory, "dict.db");
                if (HasIndex(index, 13, null) || HasIndex(legacy, 12, null) || HasIndex(legacy, 13, null))
                {
                    _legacyIndex = true;
                    _dbPath = HasIndex(index, 13, null) ? index : legacy;
                    IsLoaded = true;
                    return;
                }
                throw new FileNotFoundException("Place jitendex.zip next to OverlayApp.exe and restart.");
            }

            Directory.CreateDirectory(directory);
            StatusUpdate?.Invoke("Indexing Jitendex for the first lookup…");
            string staging = Path.Combine(directory, $"dict-{Guid.NewGuid():N}.tmp");
            try
            {
                Import(zipPath, staging, source!);
                File.Move(staging, index, overwrite: true);
                _dbPath = index;
                IsLoaded = true;
            }
            finally
            {
                if (File.Exists(staging)) File.Delete(staging);
            }
        });

        private static SqliteConnection Connect(string path, SqliteOpenMode mode, bool pooling = true) =>
            new(new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = pooling }.ToString());

        private static bool HasIndex(string path, int version, string? source)
        {
            if (!File.Exists(path)) return false;
            try
            {
                using var connection = Connect(path, SqliteOpenMode.ReadOnly, false);
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT value FROM meta WHERE key = $key AND EXISTS (SELECT 1 FROM entries LIMIT 1)";
                command.Parameters.AddWithValue("$key", "version");
                if (command.ExecuteScalar()?.ToString() != version.ToString()) return false;
                if (source == null) return true;
                command.Parameters["$key"].Value = "archive";
                return command.ExecuteScalar()?.ToString() == source;
            }
            catch (SqliteException) { return false; }
        }

        private void Import(string zipPath, string database, string source)
        {
            using var connection = Connect(database, SqliteOpenMode.ReadWriteCreate, false);
            connection.Open();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                CREATE TABLE entries (term TEXT, reading TEXT, score INTEGER, rules TEXT, json_data TEXT);
                CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT);
                """;
            command.ExecuteNonQuery();

            using var archive = ZipFile.OpenRead(zipPath);
            int imported = 0;
            int banks = 0;
            foreach (var entry in archive.Entries)
            {
                if (!entry.Name.StartsWith("term_bank_", StringComparison.Ordinal) ||
                    !entry.Name.EndsWith(".json", StringComparison.Ordinal)) continue;
                imported += ProcessJsonFile(entry, connection, transaction);
                if (++banks % 10 == 0) StatusUpdate?.Invoke($"Indexing Jitendex bank {banks}…");
            }
            if (imported == 0) throw new InvalidDataException("jitendex.zip has no readable terms. Use the Yomitan-format archive.");

            command.CommandText = """
                CREATE INDEX idx_term ON entries(term, score DESC);
                CREATE INDEX idx_reading ON entries(reading, score DESC);
                INSERT INTO meta (key, value) VALUES ('version', $version), ('archive', $source);
                """;
            command.Parameters.AddWithValue("$version", DbVersion);
            command.Parameters.AddWithValue("$source", source);
            command.ExecuteNonQuery();
            transaction.Commit();
        }

        private static int ProcessJsonFile(ZipArchiveEntry entry, SqliteConnection conn, SqliteTransaction trans)
        {
            using (var stream = entry.Open())
            using (var reader = new StreamReader(stream))
            using (var jsonReader = new JsonTextReader(reader))
            {
                var termBank = JArray.Load(jsonReader);
                using var cmd = conn.CreateCommand();
                cmd.Transaction = trans;
                cmd.CommandText = "INSERT INTO entries (term, reading, score, rules, json_data) VALUES ($t, $r, $s, $rules, $j)";
                var pTerm = cmd.CreateParameter(); pTerm.ParameterName = "$t"; cmd.Parameters.Add(pTerm);
                var pRead = cmd.CreateParameter(); pRead.ParameterName = "$r"; cmd.Parameters.Add(pRead);
                var pScore = cmd.CreateParameter(); pScore.ParameterName = "$s"; cmd.Parameters.Add(pScore);
                var pRules = cmd.CreateParameter(); pRules.ParameterName = "$rules"; cmd.Parameters.Add(pRules);
                var pJson = cmd.CreateParameter(); pJson.ParameterName = "$j"; cmd.Parameters.Add(pJson);

                int imported = 0;
                cmd.Prepare();
                foreach (var item in termBank)
                {
                    if (item is not JArray arr || arr.Count < 6) continue;
                    pTerm.Value = arr[0]?.ToString() ?? "";
                    pRead.Value = arr[1]?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace((string)pTerm.Value)) continue;
                    int.TryParse(arr[4].ToString(), out int score);
                    pScore.Value = score;
                    pRules.Value = arr[3]?.ToString() ?? "";

                    var storageObj = new { raw = arr[5], tags = arr[2] };
                    pJson.Value = JsonConvert.SerializeObject(storageObj);
                    cmd.ExecuteNonQuery();
                    imported++;
                }
                return imported;
            }
        }

        internal Dictionary<string, IReadOnlyList<LexicalEntry>> FindCandidates(IEnumerable<string> queries)
        {
            var results = new Dictionary<string, IReadOnlyList<LexicalEntry>>(StringComparer.Ordinal);
            if (_dbPath == null) return results;
            var missing = new List<string>();
            foreach (string term in queries.Distinct(StringComparer.Ordinal))
            {
                if (_candidates.TryGetValue(term, out var cached)) results.Add(term, cached);
                else missing.Add(term);
            }
            if (missing.Count == 0) return results;
            if (_candidates.Count > 12000) _candidates.Clear();

            using var conn = Connect(_dbPath, SqliteOpenMode.ReadOnly);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT rowid, term, reading, score, {(_legacyIndex ? "''" : "rules")} FROM entries
                WHERE term IN ($w, $normalized, $katakana) OR reading IN ($w, $normalized, $katakana)
                ORDER BY term=$w DESC, score DESC, rowid ASC LIMIT 32
                """;
            var word = cmd.Parameters.Add("$w", SqliteType.Text);
            var normalized = cmd.Parameters.Add("$normalized", SqliteType.Text);
            var katakana = cmd.Parameters.Add("$katakana", SqliteType.Text);
            cmd.Prepare();
            foreach (string term in missing)
            {
                word.Value = term;
                string hiragana = AnkiService.NormalizeReading(term);
                normalized.Value = hiragana;
                katakana.Value = string.Create(hiragana.Length, hiragana, static (output, input) =>
                {
                    for (int i = 0; i < input.Length; i++)
                        output[i] = input[i] is >= 'ぁ' and <= 'ゖ' ? (char)(input[i] + 0x60) : input[i];
                });
                var candidates = new List<LexicalEntry>();
                using var row = cmd.ExecuteReader();
                while (row.Read())
                    candidates.Add(new LexicalEntry(row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetInt32(3), row.GetString(4)));
                results[term] = candidates;
                _candidates.TryAdd(term, candidates);
            }
            return results;
        }

        internal List<DictionaryEntry> LoadDefinitions(IEnumerable<LexicalEntry[]> groups)
        {
            var entries = new List<DictionaryEntry>();
            if (_dbPath == null) return entries;
            using var conn = Connect(_dbPath, SqliteOpenMode.ReadOnly);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT json_data FROM entries WHERE rowid=$id";
            var id = cmd.Parameters.Add("$id", SqliteType.Integer);
            cmd.Prepare();
            foreach (var group in groups)
            {
                var candidate = group[0];
                var entry = new DictionaryEntry { Headword = candidate.Headword, Reading = candidate.Reading };
                var definitions = new JArray();
                var seenDefinitions = new HashSet<JToken>(JToken.EqualityComparer);
                var seenTags = new HashSet<string>(StringComparer.Ordinal);
                foreach (var row in group)
                {
                    id.Value = row.Id;
                    if (cmd.ExecuteScalar() is not string data) continue;
                    try
                    {
                        var json = JObject.Parse(data);
                        var items = json["raw"] switch
                        {
                            JArray array => (IEnumerable<JToken>)array,
                            JToken value when value.Type != JTokenType.Null => new[] { value },
                            _ => Array.Empty<JToken>()
                        };
                        foreach (var item in items)
                            if (seenDefinitions.Add(item)) definitions.Add(item.DeepClone());
                        var tags = json["tags"] switch
                        {
                            JArray values => values.Values<string>().OfType<string>(),
                            JValue { Type: JTokenType.String } value => value.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries),
                            _ => Array.Empty<string>()
                        };
                        entry.Tags.AddRange(tags.Where(seenTags.Add));
                    }
                    catch (JsonException) { }
                }
                entry.RawDefinition = definitions;
                entries.Add(entry);
            }
            return entries;
        }

        public List<Sense> ExtractSenses(JToken? rawToken)
        {
            var senses = new List<Sense>();
            if (rawToken == null) return senses;
            if (rawToken is JArray items)
            {
                foreach (var item in items)
                {
                    if (item.Type == JTokenType.String)
                        senses.Add(new Sense { Glossaries = new List<string> { item.ToString() } });
                    else Walk(item, senses);
                }
            }
            else Walk(rawToken, senses);
            return senses.Where(s => s.Glossaries.Count != 0).ToList();
        }

        private void Walk(JToken? t, List<Sense> senses)
        {
            if (t is JArray arr) { foreach (var c in arr) Walk(c, senses); return; }
            if (t is not JObject obj) return;

            string type = obj["data"]?["content"]?.ToString() ?? "";

            if (type == "sense-group")
            {
                var newSense = new Sense();
                if (obj["content"] is JArray children)
                {
                    foreach (var c in children)
                    {
                        if (c is JObject cObj && cObj["data"]?["content"]?.ToString() == "part-of-speech-info")
                            newSense.PoSTags.Add(GetPlainString(cObj["content"]));
                    }
                }
                senses.Add(newSense);
                Walk(obj["content"], senses);
            }
            else if (type == "glossary")
            {
                if (senses.Count == 0) senses.Add(new Sense());
                var target = senses.Last();

                if (obj["content"] is JArray items)
                {
                    foreach (var item in items)
                    {
                        var def = GetPlainString(item);
                        if (!string.IsNullOrWhiteSpace(def)) target.Glossaries.Add(def);
                    }
                }
                else
                {
                    var def = GetPlainString(obj["content"]);
                    if (!string.IsNullOrWhiteSpace(def)) target.Glossaries.Add(def);
                }
            }
            else if (type == "example-sentence")
            {
                if (senses.Count == 0) senses.Add(new Sense());
                var ex = new ExampleSentence();
                if (obj["content"] is JArray parts)
                {
                    foreach (var p in parts)
                    {
                        string pt = (p as JObject)?["data"]?["content"]?.ToString() ?? "";
                        if (pt == "example-sentence-a") ex.Japanese = GetPlainString(p);
                        if (pt == "example-sentence-b") ex.English = GetPlainString(p);
                    }
                }
                if (!string.IsNullOrWhiteSpace(ex.Japanese)) senses.Last().Examples.Add(ex);
            }
            else if (obj["content"] != null)
            {
                Walk(obj["content"], senses);
            }
        }

        private string GetPlainString(JToken? token)
        {
            if (token == null) return "";
            if (token.Type == JTokenType.String) return token.ToString();
            if (token is JArray arr) return string.Join("", arr.Select(GetPlainString));
            if (token is JObject obj)
            {
                if (obj["tag"]?.ToString() == "rt") return "";
                return GetPlainString(obj["content"]);
            }
            return "";
        }
    }
}
