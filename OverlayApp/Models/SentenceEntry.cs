using System.Collections.ObjectModel;

namespace OverlayApp.Models
{
    public class SentenceEntry
    {
        public string Text { get; init; } = "";
        public string Source { get; init; } = "Clipboard";
        public System.DateTimeOffset CapturedAt { get; init; } = System.DateTimeOffset.Now;
        public byte[]? Screenshot { get; set; }
        internal string? ScreenshotPath { get; set; }
        public ObservableCollection<Token> Tokens { get; set; } = new ObservableCollection<Token>();
    }
}
