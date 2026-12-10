using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OverlayApp.Models
{
    public class Token : INotifyPropertyChanged
    {
        public string Surface { get; set; } = "";
        public string OriginalForm { get; set; } = "";
        public string Reading { get; set; } = "";
        public string Inflection { get; set; } = "";
        public string DictionaryFallback { get; set; } = "";
        public bool MayBePotential { get; set; }
        public string PartOfSpeech { get; set; } = "";
        public bool IsWord { get; set; } = true;
        public int JlptLevel { get; set; } = 0;
        public int Start { get; set; }
        public bool WasSeen { get; set; }
        internal bool KatakanaRun { get; set; }
        internal bool UnmatchedKatakana { get; set; }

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
