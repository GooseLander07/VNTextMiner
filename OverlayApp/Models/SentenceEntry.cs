using System.Collections.ObjectModel;

namespace OverlayApp.Models
{
    public class SentenceEntry
    {
        public ObservableCollection<Token> Tokens { get; set; } = new ObservableCollection<Token>();
    }
}