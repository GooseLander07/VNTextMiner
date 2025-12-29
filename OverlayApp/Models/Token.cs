using System.ComponentModel;
using System.Runtime.CompilerServices;
using OverlayApp.Services; // For accessing Config

namespace OverlayApp.Models
{
    public class Token : INotifyPropertyChanged
    {
        public string Surface { get; set; } = "";
        public string OriginalForm { get; set; } = "";
        public string Reading { get; set; } = "";
        public string PartOfSpeech { get; set; } = "";
        public bool IsWord { get; set; } = true;
        public int JlptLevel { get; set; } = 0;

        // --- NEW: Controls visibility based on Global Setting ---
        // Initialize with current config
        private bool _showJlpt = ConfigService.Current.ShowJlptIndicators;
        public bool ShowJlpt
        {
            get => _showJlpt;
            set { _showJlpt = value; OnPropertyChanged(); }
        }

        private bool _isHighlighted;
        public bool IsHighlighted
        {
            get => _isHighlighted;
            set { _isHighlighted = value; OnPropertyChanged(); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}