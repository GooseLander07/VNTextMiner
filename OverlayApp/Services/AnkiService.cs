using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OverlayApp.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OverlayApp.Services
{
    internal sealed class AnkiConnectException(string message, Exception? innerException = null)
        : InvalidOperationException(message, innerException);

    public class AnkiService
    {
        private const string AnkiUrl = "http://127.0.0.1:8765";
        private static readonly HttpClient DefaultClient = new(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(2)
        }) { Timeout = TimeSpan.FromSeconds(8) };
        private readonly HttpClient _client;
        private static readonly Regex Markup = new("<rt\\b[^>]*>.*?</rt>|<[^>]+>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        public AnkiService() : this(DefaultClient) { }
        internal AnkiService(HttpClient client) => _client = client;

        internal async Task CheckConnectionAsync()
        {
            var version = await PostAsync("version");
            if (version.Type != JTokenType.Integer)
                throw UnexpectedResponse();
            if (version.Value<int>() < 6)
                throw new AnkiConnectException("Update the AnkiConnect add-on, then restart Anki.");
        }

        public Task<List<string>> GetDeckNames() => GetNames("deckNames");
        public Task<List<string>> GetModelNames() => GetNames("modelNames");
        public Task<List<string>> GetModelFields(string modelName) => GetNames("modelFieldNames", new { modelName });

        internal async Task EnsureVocabularyModelAsync()
        {
            const string modelName = VocabularyCard.ModelName;
            var names = await GetModelNames();
            if (!names.Contains(modelName, StringComparer.Ordinal))
            {
                try
                {
                    await PostAsync("createModel", new
                    {
                        modelName,
                        inOrderFields = VocabularyCard.FieldNames,
                        css = VocabularyCard.Css,
                        isCloze = false,
                        cardTemplates = new[] { new { Name = "Vocabulary", Front = VocabularyCard.Front, Back = VocabularyCard.Back } }
                    });
                }
                catch (InvalidOperationException)
                {
                    if (!await HasVocabularyFieldsAsync()) throw;
                }
            }
            if (!await HasVocabularyFieldsAsync())
                throw new InvalidOperationException($"The existing “{modelName}” note type has different fields. Select a custom note type or rename the existing one in Anki.");
        }

        private async Task<bool> HasVocabularyFieldsAsync()
        {
            var fields = await GetModelFields(VocabularyCard.ModelName);
            return !VocabularyCard.FieldNames.Except(fields, StringComparer.Ordinal).Any();
        }

        private async Task<List<string>> GetNames(string action, object? parameters = null)
        {
            var result = await PostListAsync(action, parameters);
            if (result.Any(name => name.Type != JTokenType.String)) throw UnexpectedResponse();
            return result.Select(name => name.ToString()).ToList();
        }

        public async Task<HashSet<(string Headword, string Reading)>> FindKnownAsync(
            string deck, string expressionField, string? readingField, IReadOnlyCollection<DictionaryEntry> entries)
        {
            var known = new HashSet<(string, string)>();
            if (entries.Count == 0) return known;
            var expressionTerms = entries.Select(e => e.Headword).Distinct()
                .Select(word => QuoteSearchTerm($"{EscapeSearch(expressionField)}:{EscapeSearch(WebUtility.HtmlEncode(word))}"));
            string deckName = EscapeSearch(deck);
            string query = $"{QuoteSearchTerm($"deck:{deckName}")} -{QuoteSearchTerm($"deck:{deckName}::*")}"
                + $" ({string.Join(" or ", expressionTerms)})";

            var results = await PostListAsync("findNotes", new { query });
            if (results.Any(id => id.Type != JTokenType.Integer)) throw UnexpectedResponse();
            var ids = results.Values<long>().ToList();
            if (ids.Count == 0) return known;

            var notes = await PostListAsync("notesInfo", new { notes = ids });
            var candidates = new HashSet<(string, string)>();
            foreach (var note in notes.OfType<JObject>())
            {
                string? word = ReadField(note, expressionField);
                if (word == null) continue;
                if (readingField == null)
                    candidates.Add((word, ""));
                else if (ReadField(note, readingField) is string reading)
                    candidates.Add((word, NormalizeReading(reading)));
            }
            foreach (var entry in entries)
            {
                string reading = readingField == null ? "" : NormalizeReading(entry.Reading);
                if (candidates.Contains((entry.Headword, reading))) known.Add((entry.Headword, entry.Reading));
            }
            return known;
        }

        public async Task AddNoteAsync(string deckName, string modelName, Dictionary<string, string> fields,
            string[] imageFields, string filename, byte[] image, bool compareReading)
        {
            var note = new
            {
                deckName,
                modelName,
                fields,
                tags = new[] { "VN_Mining" },
                options = new { allowDuplicate = compareReading, duplicateScope = "deck" },
                picture = new[] { new { filename, data = Convert.ToBase64String(image), fields = imageFields } }
            };

            var result = await PostAsync("addNote", new { note });
            if (result.Type != JTokenType.Integer)
                throw new InvalidOperationException("Anki did not confirm the note was saved.");
        }

        internal static string NormalizeReading(string reading)
        {
            var result = new StringBuilder();
            foreach (char c in reading.Trim().Normalize(NormalizationForm.FormKC))
                result.Append(c is >= 'ァ' and <= 'ヶ' ? (char)(c - 0x60) : c);
            return result.ToString();
        }

        private static string? ReadField(JToken note, string field)
        {
            if (note["fields"] is not JObject fields ||
                fields.GetValue(field, StringComparison.OrdinalIgnoreCase)?["value"]?.Value<string>() is not string value)
                return null;
            return WebUtility.HtmlDecode(Markup.Replace(value, "")).Trim();
        }

        private static string EscapeSearch(string value) =>
            value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("*", "\\*").Replace("_", "\\_");

        private static string QuoteSearchTerm(string value) => $"\"{value}\"";

        private async Task<JArray> PostListAsync(string action, object? parameters = null) =>
            await PostAsync(action, parameters) as JArray ?? throw UnexpectedResponse();

        private static AnkiConnectException UnexpectedResponse(Exception? inner = null) =>
            new("Unexpected response from AnkiConnect. Check the add-on in Anki and retry.", inner);

        private async Task<JToken> PostAsync(string action, object? parameters = null)
        {
            try
            {
                var json = JsonConvert.SerializeObject(new { action, version = 6, @params = parameters },
                    new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await _client.PostAsync(AnkiUrl, content).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    throw new AnkiConnectException($"AnkiConnect returned HTTP {(int)response.StatusCode}. Check the add-on settings and retry.");
                var reply = JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if (reply["error"] is JToken error && error.Type != JTokenType.Null)
                    throw new AnkiConnectException(error.ToString());
                return reply["result"] ?? throw UnexpectedResponse();
            }
            catch (HttpRequestException ex)
            {
                throw new AnkiConnectException("Anki offline. Open Anki with AnkiConnect enabled and retry.", ex);
            }
            catch (TaskCanceledException ex)
            {
                throw new AnkiConnectException("AnkiConnect timed out. Check that Anki is responsive and retry.", ex);
            }
            catch (JsonException ex)
            {
                throw UnexpectedResponse(ex);
            }
        }
    }
}
