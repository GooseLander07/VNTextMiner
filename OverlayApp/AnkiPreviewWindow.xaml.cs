using OverlayApp.Models;
using OverlayApp.Services;
using System;
using System.ComponentModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OverlayApp
{
    public partial class AnkiPreviewWindow : Window
    {
        private readonly AnkiDraft _draft;
        private readonly string _deck;
        private readonly string _model;
        private readonly Func<AnkiPreviewEdits, Task> _save;
        private bool _ready;
        private bool _saving;

        internal AnkiPreviewWindow(DictionaryEntry entry, MiningContext context, byte[] screenshot, string meaning,
            string deck, string model, Func<AnkiPreviewEdits, Task> save)
        {
            _draft = new AnkiDraft(context);
            _deck = deck;
            _model = model;
            _save = save;
            InitializeComponent();
            Word.Text = entry.Headword;
            Reading.Text = entry.Reading;
            Source.Text = context.Sentence.Source.StartsWith("OCR · ", StringComparison.Ordinal)
                ? context.Sentence.Source[6..] : context.Sentence.Source;
            DialogueEditor.Text = _draft.Dialogue;
            MeaningEditor.Text = meaning;
            var image = new BitmapImage();
            using var stream = new MemoryStream(screenshot);
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            Scene.Source = image;
            PresetChoice.IsChecked = model == VocabularyCard.ModelName;
            PresetChoice.Visibility = model == VocabularyCard.ModelName ? Visibility.Collapsed : Visibility.Visible;
            _ready = true;
            UpdatePreset();
            UpdateDialogue();
            RenderMeaning();
        }

        private bool UsePreset => PresetChoice.IsChecked == true;

        private void Preset_Changed(object sender, RoutedEventArgs e)
        {
            if (_ready) UpdatePreset();
        }

        private void UpdatePreset()
        {
            Destination.Text = $"{_deck}  ·  {(UsePreset ? VocabularyCard.ModelName : _model)}";
            MeaningEditor.Visibility = MeaningHeading.Visibility = UsePreset ? Visibility.Visible : Visibility.Collapsed;
            PresetExplanation.Text = UsePreset
                ? "The card asks for the word. The answer shows its reading, meaning, dialogue, and scene."
                : "Your custom Anki template controls how these fields appear during review.";
        }

        private void Meaning_Changed(object sender, TextChangedEventArgs e)
        {
            if (_ready) RenderMeaning();
        }

        private void RenderMeaning() => MeaningPreview.Text = MeaningEditor.Text.Trim();

        private void Dialogue_Changed(object sender, TextChangedEventArgs e)
        {
            if (_ready) UpdateDialogue();
        }

        private void UpdateDialogue()
        {
            _draft.Edit(DialogueEditor.Text);
            DialoguePreview.Inlines.Clear();
            if (_draft.HasHighlight)
            {
                int end = _draft.Start + _draft.Length;
                DialoguePreview.Inlines.Add(new Run(_draft.Dialogue[.._draft.Start]));
                DialoguePreview.Inlines.Add(new Bold(new Run(_draft.Dialogue[_draft.Start..end])) { Foreground = Brushes.RoyalBlue });
                DialoguePreview.Inlines.Add(new Run(_draft.Dialogue[end..]));
            }
            else
                DialoguePreview.Inlines.Add(new Run(_draft.Dialogue));
            Status.Text = _draft.HasHighlight ? "" : "Select the word in the edited dialogue and choose Highlight selection.";
        }

        private void Join_Click(object sender, RoutedEventArgs e)
        {
            DialogueEditor.Text = Regex.Replace(DialogueEditor.Text, @"[ \t]*[\r\n]+[ \t]*", match =>
            {
                int next = match.Index + match.Length;
                return match.Index > 0 && next < DialogueEditor.Text.Length &&
                    char.IsAsciiLetterOrDigit(DialogueEditor.Text[match.Index - 1]) &&
                    char.IsAsciiLetterOrDigit(DialogueEditor.Text[next]) ? " " : "";
            });
        }

        private void Highlight_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(DialogueEditor.SelectedText))
            {
                Status.Text = "Select the word in the dialogue box first.";
                return;
            }
            _draft.Highlight(DialogueEditor.SelectionStart, DialogueEditor.SelectionLength);
            UpdateDialogue();
        }

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            if (_saving) return;
            if (!_draft.HasHighlight)
            {
                Status.Text = "Select the word in the dialogue box and choose Highlight selection.";
                return;
            }
            if (UsePreset && string.IsNullOrWhiteSpace(MeaningEditor.Text))
            {
                Status.Text = "Enter a meaning before saving.";
                return;
            }
            var edits = new AnkiPreviewEdits(_draft.Dialogue, _draft.Start, _draft.Length, MeaningEditor.Text, UsePreset);
            _saving = true;
            Editor.IsEnabled = PresetChoice.IsEnabled = SaveButton.IsEnabled = CancelButton.IsEnabled = false;
            Status.Text = "Saving to Anki…";
            try
            {
                await _save(edits);
                _saving = false;
                DialogResult = true;
            }
            catch (Exception ex) { Status.Text = ex.Message; }
            finally
            {
                _saving = false;
                Editor.IsEnabled = PresetChoice.IsEnabled = SaveButton.IsEnabled = CancelButton.IsEnabled = true;
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (_saving) e.Cancel = true;
            base.OnClosing(e);
        }
    }
}
