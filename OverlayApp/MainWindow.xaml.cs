using OverlayApp.Models;
using OverlayApp.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace OverlayApp
{
    public class FieldMapViewModel
    {
        public string FieldName { get; init; } = "";
        private string _selectedToken = "";
        public string SelectedToken
        {
            get => _selectedToken;
            set
            {
                if (value == null || value == _selectedToken) return;
                _selectedToken = value;
                SelectedTokenChanged?.Invoke();
            }
        }
        internal event Action? SelectedTokenChanged;
        public IReadOnlyList<string> AvailableTokens => SupportedTokens;

        internal static readonly string[] SupportedTokens =
        {
            "", "{expression}", "{reading}", "{furigana}", "{furigana-plain}", "{glossary}",
            "{glossary-brief}", "{sentence}", "{sentence-furigana}", "{screenshot}", "{clipboard-text}",
            "{url}", "{part-of-speech}"
        };
    }

    public partial class MainWindow : Window
    {
        private const int WmClipboardUpdate = 0x031D;
        private readonly DictionaryService _dictService = new();
        private readonly AnkiService _ankiService = new();
        private readonly DispatcherTimer _clipboardTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
        private readonly HashSet<string> _seenTerms = new(StringComparer.Ordinal);
        private readonly HashSet<(string, string)> _lookedUpTerms = new();
        private readonly OcrHistory _ocrHistory = new(OcrHistory.DefaultPath);
        private readonly List<Token> _highlighted = new();
        private TextAnalyzer? _analyzer;
        private JapaneseLookup? _japaneseLookup;
        private SettingsWindow? _settingsPanel;
        private LookupWindow? _lookup;
        private ICollectionView? _historyView;
        private SentenceEntry? _selectedHistory;
        private readonly List<SentenceEntry> _pendingHistoryWrites = new();
        private bool _loadingHistory = true;
        private IntPtr _windowHandle;
        private string _lastClipboardText = "";
        private string _dictionaryStatus = "Loading the dictionary…";
        private bool _isPaused;
        private bool _clipboardBusy;
        private bool _clipboardPending;
        private bool _lookupInProgress;
        private bool _gameLookupPending;
        private bool _addingNote;
        private bool _closed;
        private int _lookupVersion;
        private int _mappingVersion;
        private string? _ankiMappingError;

        public ObservableCollection<FieldMapViewModel> CurrentMappings { get; } = new();
        public ObservableCollection<SentenceEntry> History { get; } = new();

        [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        public MainWindow()
        {
            ConfigService.Load();
            InitializeComponent();
            var config = ConfigService.Current;
            ChkPause.IsChecked = config.IsPaused;
            if (config.WindowHeight >= MinHeight)
            {
                Top = config.WindowTop;
                Left = config.WindowLeft;
                Width = Math.Max(MinWidth, config.WindowWidth);
                Height = config.WindowHeight;
            }
            else WindowStartupLocation = WindowStartupLocation.CenterScreen;
            _historyView = CollectionViewSource.GetDefaultView(History);
            _historyView.Filter = MatchesHistoryFilter;
            HistoryList.ItemsSource = _historyView;
            _settingsPanel = new SettingsWindow(this, _ankiService);
            SettingsTab.Content = _settingsPanel;
            Activated += (_, _) =>
            {
                if (!_selectingRegion) HideGameSurfaceForDashboard();
            };
            _clipboardTimer.Tick += (_, _) => CheckClipboard();
            _dictService.StatusUpdate += status => Dispatcher.BeginInvoke(() => SetDictionaryStatus(status));
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            Loaded -= Window_Loaded;
            _windowHandle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(_windowHandle)?.AddHook(WndProc);
            if (!AddClipboardFormatListener(_windowHandle)) _clipboardTimer.Start();
            InitializeGameOverlay();
            _ = LoadHistoryAsync();
            SetDictionaryStatus("Loading Japanese dictionaries…");
            try
            {
                var analyzer = Task.Run(() => new TextAnalyzer());
                var lookup = Task.Run(() =>
                {
                    string root = AppContext.BaseDirectory;
                    return new JapaneseLookup(_dictService, new JlptService(root), new TermMetadata(root));
                });
                var dictionary = _dictService.InitializeAsync(Path.Combine(AppContext.BaseDirectory, "jitendex.zip"));
                _analyzer = await analyzer;
                _gameFingerprint = null;
                if (HistoryList.SelectedItem is SentenceEntry) RefreshHistorySelection();
                await dictionary;
                _japaneseLookup = await lookup;
                _gameFingerprint = null;
                if (HistoryList.SelectedItem is SentenceEntry) RefreshHistorySelection();
                SetDictionaryStatus(_analyzer.Error == null ? "Ready" : "Ready · Dictionary segmentation");
            }
            catch (Exception ex) { SetDictionaryStatus(ex.Message); }

            CheckClipboard();
            if (!_closed)
                await UpdateFieldMappings(ConfigService.GetAnkiModel(ConfigService.Current.AnkiDeck));
        }

        private void SetDictionaryStatus(string status)
        {
            if (_closed) return;
            _dictionaryStatus = status;
            StatusText.Text = status;
            StatusText.ToolTip = StatusText.Text;
        }

        public async Task<string?> UpdateFieldMappings(string modelName)
        {
            int version = ++_mappingVersion;
            CurrentMappings.Clear();
            _ankiMappingError = null;
            if (modelName == VocabularyCard.ModelName) return null;
            ConfigService.Current.SavedMappings.TryGetValue(modelName, out var saved);
            List<string> fields;
            string? error = null;
            try { fields = await _ankiService.GetModelFields(modelName); }
            catch (AnkiConnectException ex)
            {
                error = ex.Message;
                fields = saved?.Keys.ToList() ?? new List<string>();
            }
            if (_closed || version != _mappingVersion ||
                modelName != ConfigService.GetAnkiModel(ConfigService.Current.AnkiDeck)) return null;
            _ankiMappingError = error;

            var automatic = ChooseAutomaticMappings(fields, saved);
            foreach (string field in fields)
            {
                string token = saved != null && saved.TryGetValue(field, out var savedToken) ? savedToken :
                    automatic.GetValueOrDefault(field, "");
                var mapping = new FieldMapViewModel
                {
                    FieldName = field,
                    SelectedToken = FieldMapViewModel.SupportedTokens.Contains(token) ? token : ""
                };
                mapping.SelectedTokenChanged += () =>
                {
                    if (version != _mappingVersion) return;
                    ConfigService.Current.SavedMappings[modelName] =
                        CurrentMappings.ToDictionary(m => m.FieldName, m => m.SelectedToken);
                    ConfigService.Save();
                };
                CurrentMappings.Add(mapping);
            }
            return error;
        }

        private static Dictionary<string, string> ChooseAutomaticMappings(IEnumerable<string> fields, Dictionary<string, string>? saved)
        {
            var occupied = new HashSet<string>(saved?.Values.Select(FieldRole) ?? Enumerable.Empty<string>());
            var result = new Dictionary<string, string>();
            foreach (var field in fields.Where(field => saved?.ContainsKey(field) != true)
                .OrderByDescending(field => field.Equals("Sentence", StringComparison.OrdinalIgnoreCase) ||
                    field.Equals("Screenshot", StringComparison.OrdinalIgnoreCase) || field.Equals("Expression", StringComparison.OrdinalIgnoreCase)))
            {
                string token = AutoMap(field);
                if (token != "" && occupied.Add(FieldRole(token))) result[field] = token;
            }
            return result;
        }

        private static string FieldRole(string token) =>
            token is "{sentence-furigana}" or "{clipboard-text}" ? "{sentence}" : token;

        private static string AutoMap(string field)
        {
            string name = field.ToLowerInvariant();
            if (name.Contains("audio") || name.Contains("pitch") || name.Contains("frequency")) return "";
            if (name.Contains("pic") || name.Contains("image") || name.Contains("screen")) return "{screenshot}";
            if (name.Contains("furigana"))
                return name.Contains("sentence") || name.Contains("context") ? "{sentence-furigana}" : "{furigana}";
            if (name is "front" or "term" || name.Contains("word") || name.Contains("expression") || name.Contains("kanji")) return "{expression}";
            if (name.Contains("reading") || name.Contains("kana")) return "{reading}";
            if (name.Contains("sentence") || name.Contains("context")) return "{sentence}";
            if (name == "back" || name.Contains("meaning") || name.Contains("glossary") || name.Contains("def")) return "{glossary}";
            return "";
        }

        private async void CheckClipboard()
        {
            if (_isPaused || _closed) return;
            if (_clipboardBusy)
            {
                _clipboardPending = true;
                return;
            }
            _clipboardBusy = true;
            try
            {
                // Clipboard ownership can briefly outlast the notification.
                string text = "";
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    try { text = Clipboard.GetText(); break; }
                    catch (ExternalException) when (attempt < 3) { await Task.Delay(35); }
                }
                if (string.IsNullOrWhiteSpace(text) || text == _lastClipboardText) return;
                var target = TargetGameHandle;
                byte[]? screenshot = target != IntPtr.Zero && WindowFactory.GetForegroundWindow() == target
                    ? ScreenCaptureService.CaptureJpeg(target) : null;
                var analyzer = _analyzer;
                var lookup = _japaneseLookup;
                var tokens = await Task.Run(() => lookup?.Tokenize(text, analyzer) ?? analyzer?.Analyze(text) ?? new List<Token>());
                if (_closed || _isPaused) return;
                _lastClipboardText = text;
                var sentence = new SentenceEntry { Text = text, Screenshot = screenshot, Tokens = new ObservableCollection<Token>(tokens) };
                RecordSeen(new[] { sentence });
                History.Insert(0, sentence);
                UpdateHistoryStatus();
            }
            catch (ExternalException) { }
            catch (Exception ex) { StatusText.Text = ex.Message; }
            finally
            {
                _clipboardBusy = false;
                if (_clipboardPending)
                {
                    _clipboardPending = false;
                    _ = Dispatcher.BeginInvoke(CheckClipboard);
                }
            }
        }

        private void RecordSeen(IEnumerable<SentenceEntry> sentences)
        {
            var terms = sentences.SelectMany(s => s.Tokens).Where(t => t.IsWord).ToList();
            var thisFrame = new HashSet<string>(StringComparer.Ordinal);
            foreach (var token in terms)
                token.WasSeen = _seenTerms.Contains(token.OriginalForm) || !thisFrame.Add(token.OriginalForm);
            _seenTerms.UnionWith(thisFrame);
        }

        private async void Word_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: Token token } && token.IsWord && _selectedHistory is { } sentence)
            {
                int index = sentence.Tokens.IndexOf(token);
                if (index >= 0) await LookupWordAsync(sentence, index);
            }
        }

        private async Task LookupWordAsync(SentenceEntry sentence, int start, bool singleToken = false,
            bool inGame = false, bool keepPosition = false)
        {
            if (_addingNote) return;
            var anchor = WindowFactory.CursorPosition();
            var lookup = _japaneseLookup;
            if (!_dictService.IsLoaded || lookup == null)
            {
                GetLookupWindow().Present(sentence.Text, _dictionaryStatus, Array.Empty<DictionaryEntry>(), anchor, inGame);
                return;
            }
            int version = ++_lookupVersion;
            _lookupInProgress = true;
            _gameLookupPending = inGame;
            foreach (var token in _highlighted) token.IsHighlighted = false;
            _highlighted.Clear();

            var selected = sentence.Tokens[start];
            try
            {
                var results = await Task.Run(() => lookup.Find(sentence, start, singleToken));
                if (version != _lookupVersion || _closed) return;

                foreach (var (match, entry) in results)
                {
                    int count = match.TokenCount;
                    var words = sentence.Tokens.Skip(start).Take(count).ToList();
                    int end = selected.Start + match.Length;
                    entry.Context = new MiningContext(sentence, selected.Start, match.Length);
                    string inflection = match.Inflection;
                    if (inflection.Length == 0 && end == words[^1].Start + words[^1].Surface.Length)
                        inflection = words[^1].Inflection;
                    if (inflection.Length > 0)
                    {
                        entry.InflectedSurface = sentence.Text[selected.Start..end];
                        entry.Inflection = inflection;
                    }
                    entry.SubTokens = count > 1 ? words : new List<Token>();
                    var ratings = lookup.GetRatings(match.Entry);
                    entry.Rating = ratings.FirstOrDefault();
                    entry.HasJlptData = lookup.HasJlptData;
                    entry.LookupDetails = string.Join("\n", ratings.Where(_ => ConfigService.Current.ShowJlptIndicators)
                        .Select(rating => $"{rating.Label} ({rating.Source})")
                        .Concat(lookup.DescribeMetadata(match.Entry)));
                    entry.WasSeen = (count == 1 && selected.WasSeen) || _lookedUpTerms.Contains((entry.Headword, entry.Reading));
                }

                var entries = results.Select(result => result.Entry).ToList();
                foreach (var entry in entries)
                    _lookedUpTerms.Add((entry.Headword, entry.Reading));
                if (results.Count > 0)
                {
                    for (int i = 0; i < results[0].Match.TokenCount; i++)
                    {
                        sentence.Tokens[start + i].IsHighlighted = true;
                        _highlighted.Add(sentence.Tokens[start + i]);
                    }
                }
                GetLookupWindow().Present(sentence.Text, $"No dictionary entry for {selected.Surface}", entries, anchor, inGame, keepPosition);
                _ = CheckAnkiStatusAsync(entries);
            }
            catch (Exception ex)
            {
                if (version != _lookupVersion || _closed) return;
                GetLookupWindow().Present(sentence.Text, "Dictionary lookup failed. " + ex.Message,
                    Array.Empty<DictionaryEntry>(), anchor, inGame, keepPosition);
            }
            finally
            {
                if (version == _lookupVersion) _gameLookupPending = _lookupInProgress = false;
            }
        }

        private LookupWindow GetLookupWindow()
        {
            if (_lookup != null) return _lookup;
            _lookup = new LookupWindow();
            _lookup.MineRequested += MineEntry;
            _lookup.RetryAnkiRequested += RetryAnkiStatus;
            _lookup.SubWordRequested += async (entry, token) =>
            {
                if (entry.Context is not { } context) return;
                int index = context.Sentence.Tokens.IndexOf(token);
                if (index >= 0) await LookupWordAsync(context.Sentence, index, true, _lookup.IsGameLookup, keepPosition: true);
            };
            _lookup.Dismissed += () =>
            {
                _lookupVersion++;
                _lookupInProgress = _gameLookupPending = false;
            };
            return _lookup;
        }

        private void DismissLookup() => _lookup?.Dismiss();

        private async void RetryAnkiStatus(DictionaryEntry entry)
        {
            if (!entry.CanRetryAnkiStatus || entry.IsKnown) return;
            entry.CanRetryAnkiStatus = false;
            entry.AnkiStatus = DictionaryEntry.CheckingAnkiStatus;
            if (_ankiMappingError != null)
                await UpdateFieldMappings(ConfigService.GetAnkiModel(ConfigService.Current.AnkiDeck));
            await CheckAnkiStatusAsync(new List<DictionaryEntry> { entry });
        }

        private async Task CheckAnkiStatusAsync(List<DictionaryEntry> entries)
        {
            if (entries.Count == 0) return;
            var (deck, expression, reading) = AnkiIdentity();
            if (string.IsNullOrEmpty(deck) || string.IsNullOrEmpty(expression))
            {
                foreach (var entry in entries.Where(e => e.AnkiStatus == DictionaryEntry.CheckingAnkiStatus))
                {
                    entry.AnkiStatus = string.IsNullOrEmpty(deck) ? "Choose an Anki deck in Settings." :
                        _ankiMappingError ?? "Map an expression field in Anki settings.";
                    entry.CanRetryAnkiStatus = !string.IsNullOrEmpty(deck) && _ankiMappingError != null;
                }
                return;
            }
            try
            {
                var known = await _ankiService.FindKnownAsync(deck, expression, reading, entries);
                foreach (var entry in entries)
                {
                    if (entry.IsKnown || entry.AnkiStatus != DictionaryEntry.CheckingAnkiStatus) continue;
                    entry.CanRetryAnkiStatus = false;
                    entry.IsKnown = known.Contains((entry.Headword, entry.Reading));
                    entry.AnkiStatus = entry.IsKnown
                        ? (reading == null ? "Matched by headword" : "")
                        : "New to this Anki deck";
                }
            }
            catch (AnkiConnectException ex)
            {
                foreach (var entry in entries)
                {
                    if (entry.AnkiStatus != DictionaryEntry.CheckingAnkiStatus) continue;
                    entry.AnkiStatus = ex.Message;
                    entry.CanRetryAnkiStatus = true;
                }
            }
        }

        private (string Deck, string? Expression, string? Reading) AnkiIdentity()
        {
            string deck = ConfigService.Current.AnkiDeck;
            if (ConfigService.GetAnkiModel(deck) == VocabularyCard.ModelName) return (deck, "Expression", "Reading");
            string? expression = CurrentMappings.FirstOrDefault(m => m.SelectedToken == "{expression}")?.FieldName;
            if (expression == null && CurrentMappings.Any(m => m.FieldName.Equals("Back", StringComparison.OrdinalIgnoreCase)))
            {
                expression = CurrentMappings.FirstOrDefault(m => m.SelectedToken == "" &&
                    m.FieldName.Equals("Front", StringComparison.OrdinalIgnoreCase))?.FieldName;
            }
            return (deck, expression,
                CurrentMappings.FirstOrDefault(m => m.SelectedToken == "{reading}")?.FieldName);
        }

        private async void MineEntry(Button button)
        {
            if (button.DataContext is not DictionaryEntry entry || entry.Context == null || _addingNote || entry.IsKnown) return;
            var (deck, expression, reading) = AnkiIdentity();
            var model = ConfigService.GetAnkiModel(deck);
            if (string.IsNullOrWhiteSpace(deck))
            {
                DismissLookup();
                ShowDashboard();
                MainTabs.SelectedItem = SettingsTab;
                return;
            }
            var mappings = CurrentMappings.Select(m => (m.FieldName, m.SelectedToken)).ToArray();
            var context = entry.Context;
            bool returnToGame = _lookup?.IsGameLookup == true;
            var game = TargetGameHandle;
            _addingNote = true;
            button.IsEnabled = false;
            button.Content = "Opening preview…";
            try
            {
                byte[]? screenshot = context.Sentence.Screenshot;
                if (screenshot == null && context.Sentence.ScreenshotPath is string imagePath && File.Exists(imagePath))
                    screenshot = await File.ReadAllBytesAsync(imagePath);
                if (screenshot is not { Length: > 0 })
                    throw new InvalidOperationException("This dialogue has no game screenshot. Pick the word in-game or use a capture with its image.");

                var preview = new AnkiPreviewWindow(entry, context, screenshot,
                    VocabularyCard.BriefMeaning(_dictService.ExtractSenses(entry.RawDefinition)), deck, model,
                    edits => SaveCardAsync(entry, context, screenshot, deck, model, expression, reading, mappings, edits));
                DismissLookup();
                bool? saved;
                try { saved = preview.ShowDialog(); }
                finally
                {
                    if (returnToGame && _gameMode && WindowFactory.IsOpen(game)) WindowFactory.SetForegroundWindow(game);
                }
                if (saved == true)
                {
                    StatusText.Text = $"Saved {entry.Headword} to {deck}";
                    if (model != ConfigService.GetAnkiModel(deck) && _settingsPanel != null)
                        await _settingsPanel.SelectDeckModelAsync();
                }
            }
            catch (Exception ex)
            {
                entry.AnkiStatus = ex.Message;
            }
            finally
            {
                _addingNote = false;
                button.Content = "Preview Anki card";
                button.IsEnabled = true;
            }
        }

        private async Task SaveCardAsync(DictionaryEntry entry, MiningContext original, byte[] screenshot, string deck, string model,
            string? expression, string? reading, (string Field, string Token)[] mappings, AnkiPreviewEdits edits)
        {
            if (!edits.UsePreset && string.IsNullOrEmpty(expression))
                throw new InvalidOperationException("Map an expression field for this note type, or select VNTextMiner Vocabulary above.");

            if (edits.UsePreset) await _ankiService.EnsureVocabularyModelAsync();
            string selectedExpression = edits.UsePreset ? "Expression" : expression!;
            string? selectedReading = edits.UsePreset ? "Reading" : reading;
            var known = await _ankiService.FindKnownAsync(deck, selectedExpression, selectedReading, new[] { entry });
            if (edits.UsePreset && model != VocabularyCard.ModelName && expression != null && expression != selectedExpression)
                known.UnionWith(await _ankiService.FindKnownAsync(deck, expression, reading, new[] { entry }));
            if (known.Contains((entry.Headword, entry.Reading)))
            {
                entry.IsKnown = true;
                entry.CanRetryAnkiStatus = false;
                entry.AnkiStatus = "Already in this deck";
                throw new InvalidOperationException("This word is already in the selected deck.");
            }

            var sentence = original.Sentence;
            if (sentence.Text != edits.Dialogue)
            {
                var analyzer = _analyzer;
                var tokens = !edits.UsePreset && mappings.Any(m => m.Token == "{sentence-furigana}") && analyzer != null
                    ? await Task.Run(() => analyzer.Analyze(edits.Dialogue)) : new List<Token>();
                sentence = new SentenceEntry
                {
                    Text = edits.Dialogue, Source = sentence.Source, CapturedAt = sentence.CapturedAt,
                    Tokens = new ObservableCollection<Token>(tokens)
                };
            }
            var context = new MiningContext(sentence, edits.Start, edits.Length);
            Dictionary<string, string> fields;
            string[] imageFields;
            if (edits.UsePreset)
            {
                fields = VocabularyCard.Fields(entry, edits.Meaning, FormatSentence(context, false), sentence.Source);
                imageFields = new[] { "Scene" };
            }
            else
            {
                fields = BuildFields(entry, context, mappings);
                fields[selectedExpression] = Encode(entry.Headword);
                imageFields = EnsureCardContext(fields, mappings, context);
            }
            string saveModel = edits.UsePreset ? VocabularyCard.ModelName : model;
            await _ankiService.AddNoteAsync(deck, saveModel, fields, imageFields, $"vntm_{Guid.NewGuid():N}.jpg", screenshot, selectedReading != null);
            if (model != saveModel) ConfigService.SetAnkiModel(deck, saveModel);
            entry.IsKnown = true;
            entry.CanRetryAnkiStatus = false;
            entry.AnkiStatus = "Saved with dialogue and screenshot";
        }

        private static string[] EnsureCardContext(Dictionary<string, string> fields, (string Field, string Token)[] mappings,
            MiningContext context)
        {
            string? sentenceField = mappings.FirstOrDefault(m => m.Token is "{sentence}" or "{sentence-furigana}").Field;
            string[] imageFields = mappings.Where(m => m.Token == "{screenshot}").Select(m => m.Field).ToArray();
            if (sentenceField == null)
            {
                sentenceField = mappings.FirstOrDefault(m => m.Token is "{glossary}" or "{glossary-brief}" or "{clipboard-text}").Field
                    ?? imageFields.FirstOrDefault()
                    ?? mappings.FirstOrDefault(m => m.Token == "" && m.Field.Equals("Back", StringComparison.OrdinalIgnoreCase)).Field;
                if (sentenceField == null)
                    throw new InvalidOperationException("Map a sentence, glossary, or screenshot field in Anki settings to save the dialogue.");

                string sentence = FormatSentence(context, false);
                var mapping = mappings.First(m => m.Field == sentenceField);
                if (mapping.Token == "{clipboard-text}" || !fields.TryGetValue(sentenceField, out string? existing) ||
                    string.IsNullOrWhiteSpace(existing))
                    fields[sentenceField] = sentence;
                else
                    fields[sentenceField] = existing + "<div>" + sentence + "</div>";
            }
            return imageFields.Length > 0 ? imageFields : new[] { sentenceField };
        }

        private Dictionary<string, string> BuildFields(DictionaryEntry entry, MiningContext context,
            IEnumerable<(string Field, string Token)> mappings)
        {
            string word = Encode(entry.Headword);
            string reading = Encode(entry.Reading);
            var senses = _dictService.ExtractSenses(entry.RawDefinition);
            var fields = new Dictionary<string, string>();
            foreach (var (field, token) in mappings)
            {
                string value = token switch
                {
                    "{expression}" => word,
                    "{reading}" => reading,
                    "{furigana}" => Ruby(entry.Headword, entry.Reading),
                    "{furigana-plain}" => string.IsNullOrEmpty(reading) || reading == word ? word : $"{word}[{reading}]",
                    "{glossary}" => Export_To_Anki.GenerateGlossaryHtml(senses),
                    "{glossary-brief}" => Encode(senses.SelectMany(s => s.Glossaries).FirstOrDefault() ?? ""),
                    "{sentence}" => FormatSentence(context, false),
                    "{sentence-furigana}" => FormatSentence(context, true),
                    "{clipboard-text}" => Encode(context.Sentence.Text),
                    "{url}" => "VNTextMiner",
                    "{part-of-speech}" => Encode(string.Join(", ", senses.SelectMany(s => s.PoSTags).Concat(entry.Tags).Distinct())),
                    _ => ""
                };
                if (token != "") fields[field] = value;
            }
            return fields;
        }

        private static string FormatSentence(MiningContext context, bool furigana)
        {
            int end = context.Start + context.Length;
            var sentence = context.Sentence;
            if (!furigana)
                return Encode(sentence.Text[..context.Start]) + "<b>" + Encode(sentence.Text[context.Start..end]) + "</b>" +
                    Encode(sentence.Text[end..]);
            return FormatReadingRange(sentence, 0, context.Start) + "<b>" +
                FormatReadingRange(sentence, context.Start, end) + "</b>" + FormatReadingRange(sentence, end, sentence.Text.Length);
        }

        private static string FormatReadingRange(SentenceEntry sentence, int start, int end)
        {
            int cursor = start;
            string text = sentence.Text;
            var html = new System.Text.StringBuilder();
            foreach (var token in sentence.Tokens)
            {
                int tokenEnd = token.Start + token.Surface.Length;
                if (tokenEnd <= start) continue;
                if (token.Start >= end) break;
                int from = Math.Max(token.Start, start);
                int to = Math.Min(tokenEnd, end);
                html.Append(Encode(text[cursor..from]));
                html.Append(token.IsWord && from == token.Start && to == tokenEnd
                    ? Ruby(token.Surface, token.Reading) : Encode(text[from..to]));
                cursor = to;
            }
            return html.Append(Encode(text[cursor..end])).ToString();
        }

        private static string Ruby(string text, string reading)
        {
            string normalized = AnkiService.NormalizeReading(reading);
            return string.IsNullOrEmpty(normalized) || normalized == "*" || normalized == AnkiService.NormalizeReading(text)
                ? Encode(text) : $"<ruby>{Encode(text)}<rt>{Encode(normalized)}</rt></ruby>";
        }
        private static string Encode(string value) => WebUtility.HtmlEncode(value).Replace("\r\n", "<br>").Replace("\n", "<br>");

        private async Task LoadHistoryAsync()
        {
            try
            {
                var entries = await Task.Run(_ocrHistory.Load);
                if (_closed) return;
                foreach (var entry in entries.AsEnumerable().Reverse()) History.Add(entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowHistoryError(ex);
            }
            finally
            {
                _loadingHistory = false;
                if (!_closed)
                {
                    foreach (var entry in _pendingHistoryWrites) PersistHistory(entry);
                    UpdateHistoryStatus();
                }
                _pendingHistoryWrites.Clear();
            }
        }

        private void SaveOcrFrame(GameFrame frame)
        {
            if (string.IsNullOrWhiteSpace(frame.Text) || frame.Text == _currentOcrEntry?.Text) return;
            var entry = new SentenceEntry
            {
                Text = frame.Text,
                Screenshot = frame.Screenshot,
                Source = "OCR · " + (_targetGame?.Title ?? ConfigService.Current.GameTitle)
            };
            _currentOcrEntry = entry;
            History.Insert(0, entry);
            UpdateHistoryStatus();
            if (_loadingHistory) _pendingHistoryWrites.Add(entry);
            else PersistHistory(entry);
        }

        private void PersistHistory(SentenceEntry entry)
        {
            try { _ocrHistory.Append(entry); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowHistoryError(ex); }
        }

        private void ShowHistoryError(Exception ex)
        {
            HistoryError.Text = "Could not save or load OCR history. " + ex.Message;
            HistoryError.Visibility = Visibility.Visible;
        }

        private bool MatchesHistoryFilter(object item)
        {
            string filter = HistoryFilter.Text.Trim();
            return item is SentenceEntry entry && (entry.Text.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                entry.Source.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        private void FilterHistory_Changed(object sender, TextChangedEventArgs e)
        {
            _historyView?.Refresh();
            UpdateHistoryStatus();
        }

        private void UpdateHistoryStatus()
        {
            if (EmptyHistory == null || _historyView == null) return;
            EmptyHistory.Text = History.Count == 0 ? "Captured dialogue will appear here." : "No dialogue matches this filter.";
            EmptyHistory.Visibility = _historyView.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        }

        private void History_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshHistorySelection();

        private async void RefreshHistorySelection()
        {
            _selectedHistory = HistoryList.SelectedItem as SentenceEntry;
            var selected = _selectedHistory;
            HistoryDetail.Visibility = selected == null ? Visibility.Collapsed : Visibility.Visible;
            HistoryWords.ItemsSource = selected?.Tokens;
            var analyzer = _analyzer;
            var lookup = _japaneseLookup;
            if (selected == null || selected.Tokens.Count > 0 || (analyzer == null && lookup == null)) return;
            try
            {
                var tokens = await Task.Run(() => lookup?.Tokenize(selected.Text, analyzer) ??
                    analyzer?.Analyze(selected.Text) ?? new List<Token>());
                if (_closed || selected != _selectedHistory) return;
                selected.Tokens = new ObservableCollection<Token>(tokens);
                HistoryWords.ItemsSource = selected.Tokens;
            }
            catch (Exception ex) { StatusText.Text = ex.Message; }
        }

        private void CopyHistory_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedHistory is not { } selected) return;
            try
            {
                Clipboard.SetText(selected.Text);
                _lastClipboardText = selected.Text;
            }
            catch (ExternalException) { StatusText.Text = "The clipboard is busy. Try again."; }
        }

        private async void Search_Click(object sender, RoutedEventArgs e) => await SearchDictionaryAsync();

        private async void Search_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await SearchDictionaryAsync();
        }

        private async Task SearchDictionaryAsync()
        {
            string query = SearchText.Text.Trim();
            if (query.Length == 0) return;
            var tokens = _analyzer?.Analyze(query);
            var word = tokens?.Count == 1 && tokens[0].Surface == query
                ? tokens[0] : new Token { Surface = query, OriginalForm = query };
            await LookupWordAsync(new SentenceEntry { Text = query, Tokens = new ObservableCollection<Token> { word } },
                0, singleToken: true);
        }

        private void HideGameSurfaceForDashboard()
        {
            if (!_gameMode || _overlay?.IsVisible != true) return;
            if (_captureFrozen) DismissGameLookup();
            else ResetGameFrame();
            _overlay.Hide();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            var config = ConfigService.Current;
            config.WindowTop = bounds.Top;
            config.WindowLeft = bounds.Left;
            config.WindowWidth = bounds.Width;
            config.WindowHeight = bounds.Height;
            ConfigService.Save();
            base.OnClosing(e);
        }

        private void Window_Closed(object sender, EventArgs e)
        {
            _closed = true;
            _gameRevision++;
            _lookupVersion++;
            _clipboardTimer.Stop();
            _gameTimer.Stop();
            if (!_ocrInProgress) _gameRecognizer?.Dispose();
            _lookup?.ClosePermanently();
            _overlay?.ClosePermanently();
            if (_windowHandle == IntPtr.Zero) return;
            RemoveClipboardFormatListener(_windowHandle);
            UnregisterShortcuts();
        }

        private void ChkPause_Checked(object sender, RoutedEventArgs e)
        {
            _isPaused = ChkPause.IsChecked == true;
            ConfigService.Current.IsPaused = _isPaused;
            if (!_isPaused) CheckClipboard();
        }

        private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == WmClipboardUpdate) _ = Dispatcher.BeginInvoke(CheckClipboard);
            if (message == WmHotkey && !_choosingShortcuts)
            {
                handled = true;
                if (wParam.ToInt32() == ToggleGameHotkey) Dispatcher.BeginInvoke(ToggleGameMode);
                if (wParam.ToInt32() == SelectRegionHotkey) Dispatcher.BeginInvoke(() => StartRegionSelection());
                if (wParam.ToInt32() == FreezeCaptureHotkey) Dispatcher.BeginInvoke(ToggleCaptureFreeze);
            }
            return IntPtr.Zero;
        }
    }
}
