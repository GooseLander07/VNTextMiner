using OverlayApp.Models;
using OverlayApp.Services;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OverlayApp
{
    public partial class SettingsWindow : Window
    {
        private MainWindow? _main; // Nullable to handle initialization state
        private AnkiService _ankiService;

        public SettingsWindow(MainWindow main, AnkiService ankiService)
        {
            // 1. Assign services BEFORE InitializeComponent just in case (though partial classes limit this)
            // Ideally we assign them, but since InitializeComponent is first, we rely on null checks in events.
            _ankiService = ankiService;

            InitializeComponent();

            // 2. Assign Main Window reference
            _main = main;

            // 3. Load Initial Config values without triggering loops
            // We temporarily remove the event handler or just rely on the null check in the handler
            OpacitySlider.Value = ConfigService.Current.Opacity;

            // 4. Initial Data Load
            RefreshWindows_Click(null, null);
            RefreshAnki_Click(null, null);

            // 5. Bind Mappings
            if (_main != null)
            {
                FieldMappingControl.ItemsSource = _main.CurrentMappings;
            }
            OpacitySlider.Value = ConfigService.Current.Opacity;
            ChkJlpt.IsChecked = ConfigService.Current.ShowJlptIndicators; // Load Saved Value

        }
        private void ChkJlpt_Changed(object sender, RoutedEventArgs e)
        {
            if (_main == null) return;

            bool isVisible = ChkJlpt.IsChecked ?? true;
            ConfigService.Current.ShowJlptIndicators = isVisible;
            ConfigService.Save();

            // Live Update existing tokens
            foreach (var sentence in _main.History)
            {
                foreach (var token in sentence.Tokens)
                {
                    token.ShowJlpt = isVisible;
                }
            }
        }

        // Appearance
        private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            // CRITICAL FIX: Stop crash during InitializeComponent
            if (_main == null) return;

            ConfigService.Current.Opacity = e.NewValue;
            _main.UpdateBackgroundOpacity(e.NewValue);
        }

        // Windows
        private void RefreshWindows_Click(object sender, RoutedEventArgs? e)
        {
            CmbWindows.ItemsSource = WindowFactory.GetOpenWindows();
        }

        private void CmbWindows_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_main == null) return;
            if (CmbWindows.SelectedItem is WindowInfo info)
                _main.SetTargetWindow(info.Handle);
        }

        // Anki
        private async void RefreshAnki_Click(object sender, RoutedEventArgs? e)
        {
            bool c = await _ankiService.CheckConnection();
            AnkiStatus.Text = c ? "Connected" : "Not Connected (Is Anki open?)";
            AnkiStatus.Foreground = c ? Brushes.LightGreen : Brushes.Red;

            if (c)
            {
                var decks = await _ankiService.GetDeckNames();
                CmbDecks.ItemsSource = decks;
                if (!string.IsNullOrEmpty(ConfigService.Current.AnkiDeck) && decks.Contains(ConfigService.Current.AnkiDeck))
                    CmbDecks.SelectedItem = ConfigService.Current.AnkiDeck;
                else if (decks.Count > 0) CmbDecks.SelectedIndex = 0;

                var models = await _ankiService.GetModelNames();
                CmbModels.ItemsSource = models;
                if (!string.IsNullOrEmpty(ConfigService.Current.AnkiModel) && models.Contains(ConfigService.Current.AnkiModel))
                    CmbModels.SelectedItem = ConfigService.Current.AnkiModel;
                else if (models.Count > 0) CmbModels.SelectedIndex = 0;
            }
        }

        private void CmbDecks_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbDecks.SelectedItem is string s) ConfigService.Current.AnkiDeck = s;
            else ConfigService.Current.AnkiDeck = CmbDecks.Text;
            ConfigService.Save();
        }

        private async void CmbModels_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_main == null) return;

            if (CmbModels.SelectedItem is string modelName)
            {
                ConfigService.Current.AnkiModel = modelName;
                await _main.UpdateFieldMappings(modelName);
                ConfigService.Save();
            }
        }

        private void MappingCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_main == null) return;

            // Save mappings whenever a dropdown changes
            string model = ConfigService.Current.AnkiModel;
            if (string.IsNullOrEmpty(model)) return;

            var map = new Dictionary<string, string>();
            foreach (var vm in _main.CurrentMappings)
            {
                map[vm.FieldName] = vm.SelectedToken;
            }
            ConfigService.Current.SavedMappings[model] = map;
            ConfigService.Save();
        }
    }
}