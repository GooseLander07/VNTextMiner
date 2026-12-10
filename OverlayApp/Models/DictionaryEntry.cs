using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Documents;
using Newtonsoft.Json.Linq;

namespace OverlayApp.Models
{
    public class DictionaryEntry : INotifyPropertyChanged
    {
        public string Headword { get; set; } = "";
        public string Reading { get; set; } = "";
        public MiningContext? Context { get; set; }
        public string InflectedSurface { get; set; } = "";
        public string Inflection { get; set; } = "";
        public bool HasInflection => InflectedSurface.Length > 0;
        public string InflectionLabel => $"{InflectedSurface}  ·  {Inflection}";
        public bool HasJlptData { get; set; }
        internal JlptRating? Rating { get; set; }
        public string LookupDetails { get; set; } = "";
        public bool HasLookupDetails => LookupDetails.Length > 0;
        public bool ShowJlptBadge => Services.ConfigService.Current.ShowJlptIndicators;
        public string JlptLabel => Rating?.Label ?? (!HasJlptData ? "JLPT data unavailable" : "JLPT unlisted");
        public string JlptSource => Rating?.Source ?? "";
        public bool WasSeen { get; set; }
        internal const string CheckingAnkiStatus = "Checking Anki…";
        private string _ankiStatus = CheckingAnkiStatus;
        public string AnkiStatus
        {
            get => _ankiStatus;
            set { _ankiStatus = value; OnPropertyChanged(); }
        }
        private bool _canRetryAnkiStatus;
        public bool CanRetryAnkiStatus
        {
            get => _canRetryAnkiStatus;
            set { _canRetryAnkiStatus = value; OnPropertyChanged(); }
        }

        // --- NEW: Store the individual tokens that make up this entry ---
        public List<Token> SubTokens { get; set; } = new List<Token>();

        private FlowDocument? _definitionDocument;
        public FlowDocument? DefinitionDocument
        {
            get => _definitionDocument;
            set { _definitionDocument = value; OnPropertyChanged(); }
        }

        private bool _isKnown = false;
        public bool IsKnown
        {
            get => _isKnown;
            set { _isKnown = value; OnPropertyChanged(); }
        }

        public JToken? RawDefinition { get; set; }
        public List<string> Tags { get; set; } = new List<string>();
        public List<Sense> Senses { get; set; } = new List<Sense>();

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    public record MiningContext(SentenceEntry Sentence, int Start, int Length);

    public class Sense
    {
        public List<string> PoSTags { get; set; } = new List<string>();
        public List<string> Glossaries { get; set; } = new List<string>();
        public List<string> Info { get; set; } = new List<string>();
        public List<ExampleSentence> Examples { get; set; } = new List<ExampleSentence>();
    }

    public class ExampleSentence
    {
        public string Japanese { get; set; } = "";
        public string English { get; set; } = "";
    }
}
