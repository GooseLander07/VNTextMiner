using OverlayApp.Services;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OverlayApp
{
    public partial class SettingsWindow : UserControl
    {
        private readonly MainWindow _main;
        private readonly AnkiService _ankiService;
        private bool _ready;
        private bool _refreshing;
        private bool _loadedOnce;
        private bool _selectingDeckModel;
        private bool _updatingGameProfile;

        public SettingsWindow(MainWindow main, AnkiService ankiService)
        {
            _main = main;
            _ankiService = ankiService;
            InitializeComponent();
            var config = ConfigService.Current;
            Theme.SelectedIndex = config.LightLookup ? 1 : 0;
            PopupWidth.Value = config.LookupWidth;
            DefinitionSize.Value = config.LookupFontSize;
            ChkJlpt.IsChecked = config.ShowJlptIndicators;
            ChkContext.IsChecked = config.ShowLookupContext;
            ChkExamples.IsChecked = config.ShowExamples;
            ChkUnderline.IsChecked = config.UnderlineHover;
            ChkAlwaysUnderline.IsChecked = config.AlwaysUnderlineJlpt;
            ChkFreezeCapture.IsChecked = config.FreezeAfterCapture;
            ScanSpeed.SelectedIndex = config.OcrIntervalMs <= 200 ? 0 : config.OcrIntervalMs >= 650 ? 2 : 1;
            FieldMappingControl.ItemsSource = _main.CurrentMappings;
            CmbModels.ItemsSource = new[] { VocabularyCard.ModelName };
            CmbModels.SelectedItem = VocabularyCard.ModelName;
            ShowModelMappings();
            _ready = true;
            Loaded += async (_, _) =>
            {
                RefreshWindows();
                if (_loadedOnce) return;
                _loadedOnce = true;
                await RefreshAnkiAsync();
            };
            UpdateShortcuts();
        }

        private void Appearance_Changed(object sender, RoutedEventArgs e)
        {
            if (!_ready) return;
            var config = ConfigService.Current;
            config.LightLookup = Theme.SelectedIndex == 1;
            config.LookupWidth = PopupWidth.Value;
            config.LookupFontSize = DefinitionSize.Value;
            config.ShowJlptIndicators = ChkJlpt.IsChecked == true;
            config.ShowLookupContext = ChkContext.IsChecked == true;
            config.ShowExamples = ChkExamples.IsChecked == true;
            config.UnderlineHover = ChkUnderline.IsChecked == true;
            config.AlwaysUnderlineJlpt = ChkAlwaysUnderline.IsChecked == true;
            ConfigService.Save();
            _main.RefreshGameWords();
        }

        private void FreezeCapture_Changed(object sender, RoutedEventArgs e)
        {
            if (!_ready || _updatingGameProfile) return;
            _main.SetGameFreezePreference(ChkFreezeCapture.IsChecked == true);
        }

        internal void UpdateGameProfile()
        {
            _updatingGameProfile = true;
            try { ChkFreezeCapture.IsChecked = ConfigService.Current.FreezeAfterCapture; }
            finally { _updatingGameProfile = false; }
        }

        private void ScanSpeed_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_ready || ScanSpeed.SelectedItem is not ComboBoxItem item || !int.TryParse(item.Tag?.ToString(), out int interval)) return;
            ConfigService.Current.OcrIntervalMs = interval;
            _main.UpdateScanInterval();
            ConfigService.Save();
        }

        internal void UpdateShortcuts()
        {
            var config = ConfigService.Current;
            ShortcutsSummary.Text = config.ShortcutsConfigured
                ? ShortcutDialog.Describe(config.ToggleOverlay) + " toggles the overlay and returns to the app. " +
                    ShortcutDialog.Describe(config.RedrawRegion) + " redraws the area. " +
                    ShortcutDialog.Describe(config.FreezeCapture) + " freezes OCR or captures the next dialogue."
                : "Choose a safety shortcut before enabling the game overlay.";
        }

        private void Shortcuts_Click(object sender, RoutedEventArgs e) => _main.EditShortcuts();

        private void RefreshWindows_Click(object sender, RoutedEventArgs e) => RefreshWindows();

        private void RefreshWindows()
        {
            _main.ResolveGameWindow();
            var windows = WindowFactory.GetOpenWindows();
            CmbWindows.ItemsSource = windows;
            CmbWindows.SelectedItem = windows.FirstOrDefault(w => w.Handle == _main.TargetGameHandle);
        }

        private void CmbWindows_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_ready && CmbWindows.SelectedItem is WindowInfo info) _main.SetTargetWindow(info);
        }

        private void SelectRegion_Click(object sender, RoutedEventArgs e)
        {
            _main.StartRegionSelection();
        }

        private async void RefreshAnki_Click(object sender, RoutedEventArgs e) => await RefreshAnkiAsync();

        private async Task RefreshAnkiAsync()
        {
            if (_refreshing) return;
            _refreshing = true;
            AnkiStatus.Text = "Connecting…";
            AnkiStatus.Foreground = new SolidColorBrush(Color.FromRgb(71, 97, 124));
            try
            {
                await _ankiService.CheckConnectionAsync();
                var decks = _ankiService.GetDeckNames();
                var models = _ankiService.GetModelNames();
                await Task.WhenAll(decks, models);
                CmbDecks.ItemsSource = decks.Result;
                CmbModels.ItemsSource = new[] { VocabularyCard.ModelName }.Concat(models.Result.Where(name => name != VocabularyCard.ModelName)).ToList();
                CmbDecks.SelectedItem = ConfigService.Current.AnkiDeck;
                await SelectDeckModelAsync();
            }
            catch (AnkiConnectException ex) { SetAnkiStatus(ex.Message); }
            finally { _refreshing = false; }
        }

        private async void CmbDecks_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_ready || _refreshing || CmbDecks.SelectedItem is not string deck) return;
            ConfigService.Current.AnkiDeck = deck;
            ConfigService.Save();
            await SelectDeckModelAsync();
        }

        private async void CmbModels_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_ready || _refreshing || _selectingDeckModel || CmbModels.SelectedItem is not string model ||
                CmbDecks.SelectedItem is not string deck) return;
            ConfigService.SetAnkiModel(deck, model);
            ShowModelMappings();
            SetAnkiStatus(await _main.UpdateFieldMappings(model));
        }

        internal async Task SelectDeckModelAsync()
        {
            string model = ConfigService.GetAnkiModel(ConfigService.Current.AnkiDeck);
            _selectingDeckModel = true;
            CmbModels.SelectedItem = model;
            _selectingDeckModel = false;
            ShowModelMappings();
            SetAnkiStatus(await _main.UpdateFieldMappings(model));
        }

        private void SetAnkiStatus(string? error)
        {
            AnkiStatus.Text = error ?? "Connected";
            AnkiStatus.Foreground = error == null ? Brushes.SeaGreen : Brushes.Firebrick;
        }

        private void ShowModelMappings()
        {
            CmbModels.IsEnabled = CmbDecks.SelectedItem is string;
            FieldMappingHeading.Visibility = FieldMappingControl.Visibility = CmbModels.SelectedItem is string model &&
                model != VocabularyCard.ModelName ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
