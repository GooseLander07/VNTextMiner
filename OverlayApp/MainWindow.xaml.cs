using OverlayApp.Models;
using OverlayApp.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace OverlayApp
{
    public class FieldMapViewModel
    {
        public string FieldName { get; set; } = "";
        public string SelectedToken { get; set; } = "";
        public List<string> AvailableTokens { get; } = new List<string>
        {
            "", "{expression}", "{reading}", "{furigana}", "{furigana-plain}",
            "{glossary}", "{glossary-brief}", "{sentence}", "{sentence-furigana}",
            "{screenshot}", "{clipboard-text}", "{url}", "{pitch-accents}",
            "{frequencies}", "{part-of-speech}", "{audio}"
        };
    }

    [SupportedOSPlatform("windows")]
    public partial class MainWindow : Window
    {
        // Services
        private TextAnalyzer? _analyzer;
        private DictionaryService? _dictService;
        private AnkiService _ankiService = new AnkiService();
        private SettingsWindow? _settingsWindow; // Logic separated

        // Hooks & Pollers
        private IntPtr _windowHandle;
        private IntPtr _nextClipboardViewer;
        private string _lastClipboardText = "";
        private bool _isPaused = false;
        private IntPtr _targetGameHandle = IntPtr.Zero;
        private DispatcherTimer _clipboardPoller;

        // Data Models
        public ObservableCollection<FieldMapViewModel> CurrentMappings { get; set; } = new ObservableCollection<FieldMapViewModel>();
        public ObservableCollection<SentenceEntry> History { get; set; } = new ObservableCollection<SentenceEntry>();

        // DLL Imports
        const int WM_DRAWCLIPBOARD = 0x0308;
        const int WM_CHANGECBCHAIN = 0x0309;
        [DllImport("User32.dll")] private static extern IntPtr SetClipboardViewer(IntPtr hWndNewViewer);
        [DllImport("User32.dll")] private static extern bool ChangeClipboardChain(IntPtr hWndRemove, IntPtr hWndNewNext);
        [DllImport("user32.dll")] private static extern int SendMessage(IntPtr hwnd, int wMsg, IntPtr wParam, IntPtr lParam);

        public MainWindow()
        {
            InitializeComponent();
            ConfigService.Load();

            // Set Initial State from Config
            UpdateBackgroundOpacity(ConfigService.Current.Opacity);
            ChkPause.IsChecked = ConfigService.Current.IsPaused;
            _isPaused = ConfigService.Current.IsPaused;

            // Restore Window Position
            this.Top = ConfigService.Current.WindowTop;
            this.Left = ConfigService.Current.WindowLeft;
            this.Width = ConfigService.Current.WindowWidth;
            this.Height = ConfigService.Current.WindowHeight;

            // Bind UI
            TextContainer.ItemsSource = History;

            // Start Back-end
            Task.Run(() => { try { _analyzer = new TextAnalyzer(); _dictService = new DictionaryService(); } catch { } });

            // Start Backup Poller
            _clipboardPoller = new DispatcherTimer();
            _clipboardPoller.Interval = TimeSpan.FromMilliseconds(500);
            _clipboardPoller.Tick += (s, e) => CheckClipboard();
            _clipboardPoller.Start();
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            // Initialize Dictionary
            if (_dictService != null)
            {
                _dictService.StatusUpdate += (msg) => Dispatcher.Invoke(() => StatusText.Text = msg);
                try { await _dictService.InitializeAsync("jitendex.zip"); StatusText.Text = _isPaused ? "Paused" : "Ready"; }
                catch { StatusText.Text = "Dict Load Error"; }
            }

            // Attempt to Load initial mappings (logic is now shared with SettingsWindow)
            if (!string.IsNullOrEmpty(ConfigService.Current.AnkiModel))
            {
                await UpdateFieldMappings(ConfigService.Current.AnkiModel);
            }

            // Initialize Clipboard Hook
            _windowHandle = new WindowInteropHelper(this).Handle;
            _nextClipboardViewer = SetClipboardViewer(_windowHandle);
            HwndSource.FromHwnd(_windowHandle)?.AddHook(WndProc);
        }

        // --- PUBLIC METHODS FOR SETTINGS WINDOW ---
        public void UpdateBackgroundOpacity(double val)
        {
            this.Background = new SolidColorBrush(Color.FromArgb((byte)(val * 255), 30, 30, 30));
        }

        public void SetTargetWindow(IntPtr handle)
        {
            _targetGameHandle = handle;
        }

        public async Task UpdateFieldMappings(string modelName)
        {
            CurrentMappings.Clear();
            var fields = await _ankiService.GetModelFields(modelName);

            Dictionary<string, string> savedMap = new Dictionary<string, string>();
            if (ConfigService.Current.SavedMappings.ContainsKey(modelName))
                savedMap = ConfigService.Current.SavedMappings[modelName];

            foreach (var field in fields)
            {
                string token = "";
                if (savedMap.ContainsKey(field))
                {
                    token = savedMap[field];
                }
                else
                {
                    // Smart Auto-Mapping
                    string f = field.ToLower();
                    if (f.Contains("word") || f.Contains("expression") || f.Contains("kanji")) token = "{expression}";
                    else if (f.Contains("reading") || f.Contains("kana")) token = "{reading}";
                    else if (f.Contains("sentence") || f.Contains("context")) token = "{sentence}";
                    else if (f.Contains("meaning") || f.Contains("glossary") || f.Contains("def")) token = "{glossary}";
                    else if (f.Contains("pic") || f.Contains("image") || f.Contains("screen")) token = "{screenshot}";
                    else if (f.Contains("audio") || f.Contains("sound")) token = "{audio}";
                    else if (f.Contains("pitch")) token = "{pitch-accents}";
                    else if (f.Contains("freq")) token = "{frequencies}";
                    else if (f.Contains("furigana")) token = "{furigana}";
                }
                CurrentMappings.Add(new FieldMapViewModel { FieldName = field, SelectedToken = token });
            }
        }

        // --- CLIPBOARD & TEXT ANALYSIS ---
        private void CheckClipboard()
        {
            if (_isPaused) return;
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    if (Clipboard.ContainsText())
                    {
                        string text = Clipboard.GetText();
                        if (!string.IsNullOrWhiteSpace(text) && text != _lastClipboardText)
                        {
                            _lastClipboardText = text;
                            StatusText.Text = "Analyzing...";

                            Task.Run(() =>
                            {
                                if (_analyzer == null) return;
                                var tokens = _analyzer.Analyze(text);

                                Dispatcher.Invoke(() =>
                                {
                                    // Add to History (Scrollable Log)
                                    var newEntry = new SentenceEntry { Tokens = new ObservableCollection<Token>(tokens) };
                                    History.Add(newEntry);
                                    if (History.Count > 50) History.RemoveAt(0); // Max history

                                    StatusText.Text = "Ready";
                                    MainScrollViewer?.ScrollToBottom();
                                });
                            });
                        }
                        return;
                    }
                }
                catch (ExternalException) { Thread.Sleep(20); }
                catch { return; }
            }
        }

        // --- INTERACTION: WORD CLICKS ---
        private async void Word_Click(object sender, RoutedEventArgs e)
        {
            if (_dictService == null || !_dictService.IsLoaded) return;
            if (sender is not Button btn || btn.Tag is not Token clickedToken) return;

            // 1. Reset Highlights
            foreach (var s in History) foreach (var t in s.Tokens) t.IsHighlighted = false;

            // 2. Find Sentence Context
            var sentence = History.FirstOrDefault(s => s.Tokens.Contains(clickedToken));
            if (sentence == null) return;
            int startIndex = sentence.Tokens.IndexOf(clickedToken);

            try
            {
                List<DictionaryEntry> finalResults = new List<DictionaryEntry>();
                int bestMatchLength = 1;
                string bestMatchSurface = clickedToken.Surface;

                // 3. Scan for Expressions (Look ahead 5 tokens)
                for (int length = 5; length >= 1; length--)
                {
                    if (startIndex + length > sentence.Tokens.Count) continue;

                    string combinedSurface = "";
                    var currentTokens = new List<Token>();
                    for (int i = 0; i < length; i++)
                    {
                        var t = sentence.Tokens[startIndex + i];
                        combinedSurface += t.Surface;
                        currentTokens.Add(t);
                    }

                    var exactMatches = await Task.Run(() => _dictService.Lookup(combinedSurface));
                    if (exactMatches.Count > 0)
                    {
                        foreach (var match in exactMatches) match.SubTokens = currentTokens;
                        finalResults.AddRange(exactMatches);
                        bestMatchLength = length;
                        bestMatchSurface = combinedSurface;
                        break;
                    }
                }

                // 4. Highlight Matched Tokens
                for (int i = 0; i < bestMatchLength; i++)
                {
                    sentence.Tokens[startIndex + i].IsHighlighted = true;
                }

                // 5. Lookup Base Form (if different from expression)
                // e.g. "Taranai" -> Show "Taru" as well
                if (clickedToken.OriginalForm != bestMatchSurface)
                {
                    var baseMatches = await Task.Run(() => _dictService.Lookup(clickedToken.OriginalForm));
                    if (baseMatches.Count > 0)
                    {
                        // Filter duplicates
                        var distinctBase = baseMatches.Where(b => !finalResults.Any(f => f.Headword == b.Headword)).ToList();
                        finalResults.AddRange(distinctBase);
                    }
                }

                // Fallback
                if (finalResults.Count == 0)
                {
                    var fallback = await Task.Run(() => _dictService.Lookup(clickedToken.OriginalForm));
                    finalResults.AddRange(fallback);
                }

                if (finalResults.Count == 0) return;

                // 6. Check Anki & Prepare UI
                CheckAnkiStatus(finalResults);
                foreach (var entry in finalResults)
                    entry.DefinitionDocument = CreateSafeDoc("Loading...");

                // Render First Item immediately
                finalResults[0].DefinitionDocument = JitendexParser.ParseToFlowDocument(finalResults[0].RawDefinition, finalResults[0].Tags);

                PopEntries.ItemsSource = finalResults;
                DictPopup.IsOpen = true;

                // Lazy Render rest
                if (finalResults.Count > 1)
                {
                    await Task.Delay(50);
                    foreach (var entry in finalResults.Skip(1))
                    {
                        entry.DefinitionDocument = JitendexParser.ParseToFlowDocument(entry.RawDefinition, entry.Tags);
                        await Task.Yield();
                    }
                }
            }
            catch (Exception ex) { MessageBox.Show("Lookup Error: " + ex.Message); }
        }

        private void SubWord_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is Token token)
            {
                // Recursive lookup logic simplified for sub-tokens
                _ = PerformTargetedLookup(token);
            }
        }

        private async Task PerformTargetedLookup(Token token)
        {
            if (_dictService == null) return;
            try
            {
                var entries = await Task.Run(() => _dictService.Lookup(token.OriginalForm));
                if (entries.Count == 0) entries = await Task.Run(() => _dictService.Lookup(token.Surface));

                if (entries.Count > 0)
                {
                    CheckAnkiStatus(entries);
                    foreach (var entry in entries)
                        entry.DefinitionDocument = JitendexParser.ParseToFlowDocument(entry.RawDefinition, entry.Tags);
                    PopEntries.ItemsSource = entries;
                }
            }
            catch { }
        }

        // --- ANKI & MINING ---

        private async void AddSpecificEntry_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.DataContext is not DictionaryEntry entry) return;

            // Prevent Duplicates
            if (entry.IsKnown) { btn.Content = "Known"; await Task.Delay(500); btn.Content = "Add +"; return; }

            try
            {
                btn.Content = "Adding..."; btn.IsEnabled = false;

                // Data Prep
                string glossaryHtml = Export_To_Anki.GenerateGlossaryHtml(entry.RawDefinition);
                if (entry.Senses == null || entry.Senses.Count == 0 && _dictService != null)
                    entry.Senses = _dictService.ExtractSenses(entry.RawDefinition);

                // Screenshot
                string screenshotHtml = "";
                if (CurrentMappings.Any(m => m.SelectedToken == "{screenshot}"))
                {
                    try
                    {
                        System.Drawing.Bitmap? bmp = null;
                        if (_targetGameHandle != IntPtr.Zero) bmp = WindowFactory.CaptureWindow(_targetGameHandle);
                        if (bmp == null)
                        {
                            var bounds = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                            bmp = new System.Drawing.Bitmap(bounds.Width, bounds.Height);
                            using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(System.Drawing.Point.Empty, System.Drawing.Point.Empty, bounds.Size);
                        }

                        if (bmp != null)
                        {
                            using (bmp) using (var ms = new MemoryStream())
                            {
                                bmp.Save(ms, ImageFormat.Jpeg);
                                string filename = $"vntm_{DateTime.Now:yyyyMMddHHmmss}_{Guid.NewGuid().ToString().Substring(0, 4)}.jpg";
                                string? err = await _ankiService.StorePicture(filename, Convert.ToBase64String(ms.ToArray()));
                                if (err == null) screenshotHtml = $"<img src=\"{filename}\" />";
                            }
                        }
                    }
                    catch { }
                }

                // Fields
                string sentenceHtml = _lastClipboardText.Replace(entry.Headword, $"<b>{entry.Headword}</b>");
                string furiganaHtml = (entry.Headword == entry.Reading) ? entry.Headword : $"<ruby>{entry.Headword}<rt>{entry.Reading}</rt></ruby>";

                var fields = new Dictionary<string, object>();
                foreach (var map in CurrentMappings)
                {
                    string val = "";
                    switch (map.SelectedToken)
                    {
                        case "{expression}": val = entry.Headword; break;
                        case "{reading}": val = entry.Reading; break;
                        case "{furigana}": val = furiganaHtml; break;
                        case "{furigana-plain}": val = $"{entry.Headword}[{entry.Reading}]"; break;
                        case "{glossary}": val = glossaryHtml; break;
                        case "{sentence}": val = sentenceHtml; break;
                        case "{sentence-furigana}": val = sentenceHtml; break;
                        case "{screenshot}": val = screenshotHtml; break;
                        case "{clipboard-text}": val = _lastClipboardText; break;
                        case "{url}": val = "VNTextMiner"; break;
                        case "{part-of-speech}": val = (entry.Tags != null) ? string.Join(", ", entry.Tags) : ""; break;
                    }
                    if (!string.IsNullOrEmpty(map.SelectedToken)) fields[map.FieldName] = val;
                }

                // Send
                string deck = ConfigService.Current.AnkiDeck;
                string model = ConfigService.Current.AnkiModel;
                if (string.IsNullOrEmpty(deck) || string.IsNullOrEmpty(model)) throw new Exception("Check Settings");

                string result = await _ankiService.AddNote(deck, model, fields, new List<string> { "VN_Mining" });

                if (!result.Contains("Error"))
                {
                    btn.Content = "Saved ✓"; btn.Background = new SolidColorBrush(Color.FromRgb(67, 160, 71));
                    entry.IsKnown = true;
                }
                else throw new Exception(result);
            }
            catch (Exception ex)
            {
                btn.Content = "Failed"; btn.Background = new SolidColorBrush(Color.FromRgb(211, 47, 47)); btn.IsEnabled = true;
                MessageBox.Show(ex.Message);
            }
        }

        private void CheckAnkiStatus(List<DictionaryEntry> entries)
        {
            var deck = ConfigService.Current.AnkiDeck;
            if (string.IsNullOrEmpty(deck)) return;
            var map = CurrentMappings.FirstOrDefault(m => m.SelectedToken == "{expression}");
            string field = map?.FieldName ?? "Word";

            _ = Task.Run(async () =>
            {
                foreach (var entry in entries)
                {
                    var ids = await _ankiService.FindNotes(deck, field, entry.Headword);
                    if (ids.Count > 0) Dispatcher.Invoke(() => entry.IsKnown = true);
                }
            });
        }

        private FlowDocument CreateSafeDoc(string text)
        {
            var p = new Paragraph(new Run(text)) { Foreground = Brushes.Gray, FontStyle = FontStyles.Italic };
            return new FlowDocument(p) { PagePadding = new Thickness(0), Background = Brushes.Transparent };
        }

        // --- WINDOW EVENTS ---

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            if (_settingsWindow == null || !_settingsWindow.IsLoaded)
            {
                _settingsWindow = new SettingsWindow(this, _ankiService);
                _settingsWindow.Closed += (s, args) => _settingsWindow = null;
                _settingsWindow.Show();
            }
            else _settingsWindow.Activate();
        }

        private void Window_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                DictPopup.IsOpen = false;
                try { this.DragMove(); } catch { }
            }
        }
        private void Close_Click(object sender, RoutedEventArgs e) => Close();
        protected override void OnClosing(CancelEventArgs e)
        {
            ConfigService.Current.WindowTop = this.Top;
            ConfigService.Current.WindowLeft = this.Left;
            ConfigService.Current.WindowWidth = this.ActualWidth;
            ConfigService.Current.WindowHeight = this.ActualHeight;
            ConfigService.Save();
            base.OnClosing(e);
        }
        private void Window_Closed(object sender, EventArgs e) => ChangeClipboardChain(_windowHandle, _nextClipboardViewer);
        private void ChkPause_Checked(object sender, RoutedEventArgs e)
        {
            _isPaused = ChkPause.IsChecked ?? false;
            StatusText.Text = _isPaused ? "Paused" : "Ready";
            ConfigService.Current.IsPaused = _isPaused;
        }
        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_DRAWCLIPBOARD) { CheckClipboard(); SendMessage(_nextClipboardViewer, msg, wParam, lParam); }
            else if (msg == WM_CHANGECBCHAIN) { if (wParam == _nextClipboardViewer) _nextClipboardViewer = lParam; else SendMessage(_nextClipboardViewer, msg, wParam, lParam); }
            return IntPtr.Zero;
        }
        private void Popup_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            DictScrollViewer?.ScrollToVerticalOffset(DictScrollViewer.VerticalOffset - e.Delta);
            e.Handled = true;
        }
    }
}